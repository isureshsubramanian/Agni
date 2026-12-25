using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SpecCommand
{
    public const string SecondOpinionOption = "--second-opinion";

    public const string Detail =
        "Reviews what each function's promise says. For checked important functions it saves quality results in the existing baseline. For every function with requires or ensures lines it shows one block: "
        + "requires lines that can never all be true, a promise that holds for any result, the score (how many wrong versions of the code the promise catches: "
        + "strong, fair or weak), the gaps, a suggested stronger promise, the read-back by a connected model and up to 3 example cases with the result the code gives. "
        + "It ends with a count line. With --second-opinion two model connections (AGNI_MODEL_A and AGNI_MODEL_B) each write a promise from the header and the "
        + "intent line alone, and those promises are compared with each other and with the file's. Exits 0 when no unmarked finding is present, 1 when an unmarked "
        + "finding or an impossible requires line is found or the file has errors, and 2 for a usage error, such as --second-opinion with fewer than two connections.";

    public const string ImpossibleSuggestion = Suggestions.ConflictNotFound;

    public const string FallbackSuggestion = Suggestions.Fallback;

    public const string NotCheckedKind = "not-checked";

    public const string SeenMark = " (marked as seen)";

    private sealed record FunctionReport(string Name, string? NotChecked, WrongVersionOutcome Score);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CheckedProgram checkedProgram,
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        bool secondOpinion = input.Options.ContainsKey(SecondOpinionOption);
        IReadOnlyList<IModelConnection> connections = SpecModels.Current();
        SyntaxTree tree = checkedProgram.EntryFile.Tree;
        (string Name, FunctionSyntax Function)[] functions =
            [.. SpecReport.CollectFunctions(tree).Where(static f => f.Value.Promises.Any()).Select(static f => (f.Key, f.Value))];

        Baseline? baseline = null;
        ContractSheet? sheet = null;
        var important = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<string> baselinePaths = Baseline.PathsFor(tree.File.Path);
        foreach (string baselinePath in baselinePaths.Where(ApprovalLock.BaselineMayExist))
        {
            string name = ApprovalLock.BaselineName(baselinePath, baselinePaths.Count > 1);
            (Baseline? previous, _, Diagnostic? baselineError) =
                await ApprovalLock.ReadAsync(tree.File, baselinePath, name, cancellationToken).ConfigureAwait(false);
            if (baselineError is null && previous is not null && !checkedProgram.HasErrors)
            {
                sheet ??= SheetBuilder.Build(tree, checkedFile: checkedProgram.EntryFile, program: checkedProgram);
                baselineError = ApprovalLock.CheckLegacyText(sheet, previous, tree.File, name);
            }

            if (baselineError is not null)
            {
                return await ReportErrorsAsync(source, input, reportPath, [baselineError], output, error, cancellationToken).ConfigureAwait(false);
            }

            baseline ??= previous;
            important.UnionWith(previous?.Important ?? []);
        }

        bool missingModels = secondOpinion && connections.Count < 2;
        if (missingModels && (checkedProgram.HasErrors
            || !functions.Any(f => important.Contains(f.Name))))
        {
            return await AgniCommandLine.ReportUsageAsync([SecondOpinionRun.FewerThanTwoConnections], input.Json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
        {
            return await ReportErrorsAsync(source, input, reportPath, diagnostics, output, error, cancellationToken).ConfigureAwait(false);
        }

        var spec = new SpecSource(source.Path, source.Text)
        {
            Check = static (probeTree, token) => ForeignCheck.CheckAsync(probeTree, ProjectTarget.Current, SingleFileCommands.CompileRoot(), token, ProjectTarget.DatabaseSettings),
            CheckProgram = ProgramCommands.LoadAsync,
            PrepareVerification = static program => LibraryProvided.ForProjectVerification(program, ProjectTarget.Project),
        };
        var budget = new SpecBudget();
        var findings = new List<SpecFinding>();
        var reports = new List<FunctionReport>();
        foreach ((string name, FunctionSyntax function) in functions)
        {
            reports.Add(await InspectAsync(spec, tree, name, function, budget, findings, cancellationToken).ConfigureAwait(false));
        }

        var checks = reports.ToDictionary(static report => report.Name, static report => report.NotChecked is null, StringComparer.Ordinal);
        if (missingModels)
        {
            await ReportUnsavedAsync(await SpecQualityBaseline.SaveAsync(source.Path, checkedProgram, checks, findings, [], cancellationToken).ConfigureAwait(false),
                error, cancellationToken).ConfigureAwait(false);
            return await AgniCommandLine.ReportUsageAsync([SecondOpinionRun.FewerThanTwoConnections], input.Json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        Dictionary<string, ExampleFunction> examples = (await ExampleCases.MakeAsync(program, entryFileOnly: true, cancellationToken).ConfigureAwait(false))
            .GroupBy(static e => e.Name, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.Ordinal);

        ReadBackRun readBack = await ReadBack.RunAllAsync(connections.Count > 0 ? connections[0] : null, tree, functions, cancellationToken).ConfigureAwait(false);
        findings.AddRange(readBack.Findings);

        SecondOpinionRunResult? opinion = null;
        if (secondOpinion)
        {
            opinion = await SecondOpinionRun.RunFileAsync(spec, connections, budget, cancellationToken).ConfigureAwait(false);
            findings.AddRange(opinion.Findings);
            foreach (SecondOpinionRecord record in opinion.Records)
            {
                if (!reports.Any(r => string.Equals(r.Name, record.Function, StringComparison.Ordinal)))
                {
                    reports.Add(new FunctionReport(record.Function, null, WrongVersionOutcome.NotTried));
                }
            }
        }

        for (int i = 0; i < findings.Count; i++)
        {
            findings[i] = await SpecSteps.SuggestAsync(spec, findings[i], budget, cancellationToken).ConfigureAwait(false);
        }

        await ReportUnsavedAsync(await SpecQualityBaseline.SaveAsync(source.Path, checkedProgram, checks, findings, opinion?.Records ?? [], cancellationToken).ConfigureAwait(false),
            error, cancellationToken).ConfigureAwait(false);
        IReadOnlySet<string> seen = SeenFindings.SeenIds(baseline, checkedProgram, findings);
        bool hasOpenFindings = findings.Any(f => IsOpen(f, seen));
        int exitCode = hasOpenFindings ? ExitCodes.Failures : ExitCodes.Success;
        if (reportPath is not null)
        {
            IReadOnlyList<SarifEntry> entries = SpecReport.ToSarifEntries(tree, diagnostics, findings);
            await SingleFileCommands.WriteReportAsync(reportPath, entries, cancellationToken).ConfigureAwait(false);
        }

        var view = new SpecView(reports, findings, examples, opinion?.Records ?? [], seen);
        if (input.Json)
        {
            await WriteLinesAsync(error, readBack.Lines, cancellationToken).ConfigureAwait(false);
            await SingleFileCommands.WriteJsonAsync(
                output,
                "spec",
                source.Path,
                hasOpenFindings ? "findings" : "checked",
                exitCode,
                diagnostics,
                [],
                w => WriteJson(w, view),
                cancellationToken).ConfigureAwait(false);
            return exitCode;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(FormatText(view).AsMemory(), cancellationToken).ConfigureAwait(false);
        await WriteLinesAsync(output, readBack.Lines, cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    private sealed record SpecView(
        IReadOnlyList<FunctionReport> Functions,
        IReadOnlyList<SpecFinding> Findings,
        IReadOnlyDictionary<string, ExampleFunction> Examples,
        IReadOnlyList<SecondOpinionRecord> Opinions,
        IReadOnlySet<string> Seen)
    {
        public SpecFinding[] Of(string function) =>
            [.. Findings.Where(f => string.Equals(f.Function, function, StringComparison.Ordinal))];

        public SecondOpinionRecord? OpinionOf(string function) =>
            Opinions.FirstOrDefault(r => string.Equals(r.Function, function, StringComparison.Ordinal));
    }

    private static bool IsOpen(SpecFinding finding, IReadOnlySet<string> seen) =>
        !string.Equals(finding.Kind, NotCheckedKind, StringComparison.Ordinal) && !seen.Contains(finding.Id);

    private static async Task<int> ReportErrorsAsync(
        SingleFileCommands.SourceInput source,
        CommandLineInput input,
        string? reportPath,
        Diagnostic[] diagnostics,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (reportPath is not null)
        {
            await SingleFileCommands.WriteReportAsync(reportPath, diagnostics.Select(SarifEntry.FromDiagnostic), cancellationToken).ConfigureAwait(false);
        }

        if (input.Json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "spec", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(SingleFileCommands.Summary(source.Path, diagnostics, []).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task WriteLinesAsync(TextWriter writer, IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        foreach (string line in lines)
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task<List<SpecFinding>> InspectAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var spec = new SpecSource(source.Path, source.Text)
        {
            Check = static (probeTree, token) => ForeignCheck.CheckAsync(probeTree, ProjectTarget.Current, SingleFileCommands.CompileRoot(), token, ProjectTarget.DatabaseSettings),
            CheckProgram = ProgramCommands.LoadAsync,
            PrepareVerification = static program => LibraryProvided.ForProjectVerification(program, ProjectTarget.Project),
        };
        var budget = new SpecBudget();
        var findings = new List<SpecFinding>();
        foreach ((string name, FunctionSyntax function) in SpecReport.CollectFunctions(tree).Where(static f => f.Value.Promises.Any()).Select(static f => (f.Key, f.Value)))
        {
            _ = await InspectAsync(spec, tree, name, function, budget, findings, cancellationToken).ConfigureAwait(false);
        }

        return findings;
    }

    private static async Task<FunctionReport> InspectAsync(
        SpecSource spec,
        SyntaxTree tree,
        string name,
        FunctionSyntax function,
        SpecBudget budget,
        List<SpecFinding> findings,
        CancellationToken cancellationToken)
    {
        PromiseSyntax[] requires = [.. function.Promises.Where(static p => p.IsRequires && p.Condition is not null)];
        PromiseSyntax[] ensures = [.. function.Promises.Where(static p => !p.IsRequires && p.Condition is not null)];
        if (requires.Length > 0)
        {
            ProbeResult impossible = await SpecProbes.ImpossibleAsync(spec, name, budget, cancellationToken).ConfigureAwait(false);
            if (NotCheckedFinding(name, impossible) is { } skipped)
            {
                findings.Add(skipped);
                return new FunctionReport(name, impossible.Reason, WrongVersionOutcome.NotTried);
            }

            if (impossible.Answer == ProbeAnswer.Holds)
            {
                string lines = string.Join("; ", requires.Select(r => "requires " + Formatter.OneLine(tree, r.Condition!)));
                findings.Add(new SpecFinding(
                    FindingId(name, "impossible-requires", lines),
                    name,
                    "impossible-requires",
                    $"{name}: the requires lines can never all be true ({lines}).",
                    ImpossibleSuggestion,
                    []));
                return new FunctionReport(name, null, WrongVersionOutcome.NotTried);
            }
        }

        if (ensures.Length == 0)
        {
            return new FunctionReport(name, null, WrongVersionOutcome.NotTried);
        }

        ProbeResult saysNothing = await SpecProbes.SaysNothingAsync(spec, name, budget, cancellationToken).ConfigureAwait(false);
        if (NotCheckedFinding(name, saysNothing) is { } notChecked)
        {
            findings.Add(notChecked);
            return new FunctionReport(name, saysNothing.Reason, WrongVersionOutcome.NotTried);
        }

        if (saysNothing.Answer == ProbeAnswer.Holds)
        {
            string lines = string.Join("; ", ensures.Select(e => "ensures " + Formatter.OneLine(tree, e.Condition!)));
            findings.Add(new SpecFinding(
                FindingId(name, "says-nothing", lines),
                name,
                "says-nothing",
                $"{name}: the promise holds for any result ({lines}).",
                FallbackSuggestion,
                []));
        }

        WrongVersionOutcome score = await SpecSteps.WrongVersionsAsync(spec, name, budget, cancellationToken).ConfigureAwait(false);
        findings.AddRange(score.Findings);
        findings.AddRange(await SpecSteps.GapsAsync(spec, name, budget, cancellationToken).ConfigureAwait(false));
        return new FunctionReport(name, null, score);
    }

    private static SpecFinding? NotCheckedFinding(string name, ProbeResult result)
    {
        if (result.Answer != ProbeAnswer.NotChecked
            || result.Reason is not (SpecProbes.NotCheckedReason or SpecProbes.MemberNotChecked or SpecProbes.BudgetUsed))
        {
            return null;
        }

        return new SpecFinding(FindingId(name, NotCheckedKind, result.Reason), name, NotCheckedKind, $"{name}: not checked ({result.Reason}).", null, []);
    }

    private static string FindingId(string function, string kind, string detail)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(function + "\n" + kind + "\n" + detail));
        string shortHex = Convert.ToHexStringLower(hash)[..4];
        return $"{function}-{kind}-{shortHex}";
    }

    private static string Inputs(IReadOnlyList<(string Name, string Value)> inputs) =>
        string.Join(", ", inputs.Select(static i => i.Name + " = " + i.Value));

    private static string FormatText(SpecView view)
    {
        var text = new StringBuilder();
        foreach (FunctionReport function in view.Functions)
        {
            SpecFinding[] mine = view.Of(function.Name);
            int open = mine.Count(f => IsOpen(f, view.Seen));
            string state = function.NotChecked is not null
                ? "not checked"
                : open == 0 ? "ok" : string.Create(CultureInfo.InvariantCulture, $"{open} {(open == 1 ? "finding" : "findings")}");
            text.Append(function.Name).Append(": ").Append(state).Append('\n');
            foreach (SpecFinding finding in mine)
            {
                text.Append("  [").Append(finding.Kind).Append("] ").Append(finding.Message);
                if (view.Seen.Contains(finding.Id))
                {
                    text.Append(SeenMark);
                }

                text.Append('\n').Append("    id: ").Append(finding.Id).Append('\n');
                if (finding.Inputs.Count > 0)
                {
                    text.Append("    inputs: ").Append(Inputs(finding.Inputs)).Append('\n');
                }

                if (!string.IsNullOrWhiteSpace(finding.Suggestion))
                {
                    text.Append("    suggestion: ").Append(finding.Suggestion).Append('\n');
                }
            }

            if (function.NotChecked is not null)
            {
                continue;
            }

            text.Append("  score: ").Append(SpecScore.Text(function.Score.Caught, function.Score.Tried)).Append('\n');
            AppendExamples(text, view, function.Name);
            if (view.OpinionOf(function.Name) is { } record)
            {
                text.Append("  second opinion: ").Append(record.Outcome).Append(" (").Append(record.ModelA).Append(", ").Append(record.ModelB).Append(')');
                if (record.Inputs.Count > 0)
                {
                    text.Append(" for ").Append(Inputs(record.Inputs));
                }

                if (record.Outcome != SecondOpinionRecord.Agree && record.Reason.Length > 0)
                {
                    text.Append(": ").Append(record.Reason);
                }

                text.Append('\n');
            }
        }

        text.Append(CountLine(view)).Append('\n');
        return text.ToString();
    }

    private static void AppendExamples(StringBuilder text, SpecView view, string function)
    {
        if (!view.Examples.TryGetValue(function, out ExampleFunction? examples))
        {
            return;
        }

        if (examples.Cases.Count == 0)
        {
            text.Append("  examples: none (").Append(examples.Reason).Append(")\n");
            return;
        }

        text.Append("  examples:\n");
        foreach (ExampleCase example in examples.Cases)
        {
            string inputs = example.Inputs.Count == 0 ? "no inputs" : string.Join(", ", example.Inputs.Select(static i => i.Name + " = " + i.Text));
            text.Append("    ").Append(example.Id).Append("  ").Append(inputs).Append(" gives ").Append(example.Result).Append('\n');
        }
    }

    private static string CountLine(SpecView view)
    {
        int functions = view.Functions.Count;
        int impossible = view.Findings.Count(static f => f.Kind == "impossible-requires");
        int weak = view.Findings.Where(static f => f.Kind is "says-nothing" or "wrong-version").Select(static f => f.Function).Distinct(StringComparer.Ordinal).Count();
        int gaps = view.Findings.Count(static f => f.Kind is "case-gap" or "field-gap");
        int suggestions = view.Findings.Count(static f => !string.IsNullOrWhiteSpace(f.Suggestion));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{functions} {(functions == 1 ? "function" : "functions")} checked: {impossible} impossible, {weak} weak, {gaps} {(gaps == 1 ? "gap" : "gaps")}; {suggestions} {(suggestions == 1 ? "suggestion" : "suggestions")}.");
    }

    private static void WriteJson(Utf8JsonWriter w, SpecView view)
    {
        w.WriteStartArray("findings");
        foreach (SpecFinding finding in view.Findings)
        {
            SpecReport.WriteFinding(w, finding);
        }

        w.WriteEndArray();
        w.WriteStartArray("functions");
        foreach (FunctionReport function in view.Functions)
        {
            w.WriteStartObject();
            w.WriteString("name", function.Name);
            if (function.NotChecked is not null)
            {
                w.WriteString("notChecked", function.NotChecked);
            }
            else
            {
                w.WriteStartObject("score");
                w.WriteNumber("caught", function.Score.Caught);
                w.WriteNumber("tried", function.Score.Tried);
                if (SpecScore.Word(function.Score.Caught, function.Score.Tried) is { } word)
                {
                    w.WriteString("word", word);
                }
                else
                {
                    w.WriteNull("word");
                }

                w.WriteEndObject();
                WriteExamples(w, view, function.Name);
                if (view.OpinionOf(function.Name) is { } record)
                {
                    w.WriteStartObject("secondOpinion");
                    w.WriteString("outcome", record.Outcome);
                    w.WriteString("modelA", record.ModelA);
                    w.WriteString("modelB", record.ModelB);
                    w.WriteString("reason", record.Reason);
                    w.WriteEndObject();
                }
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteExamples(Utf8JsonWriter w, SpecView view, string function)
    {
        w.WriteStartArray("examples");
        if (view.Examples.TryGetValue(function, out ExampleFunction? examples))
        {
            foreach (ExampleCase example in examples.Cases)
            {
                w.WriteStartObject();
                w.WriteString("id", example.Id);
                w.WriteStartArray("inputs");
                foreach (GeneratedInput input in example.Inputs)
                {
                    w.WriteStartObject();
                    w.WriteString("name", input.Name);
                    w.WriteString("value", input.Text);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteString("result", example.Result);
                w.WriteEndObject();
            }
        }

        w.WriteEndArray();
        if (examples is { Cases.Count: 0 })
        {
            w.WriteString("examplesReason", examples.Reason);
        }
    }

    private static async Task ReportUnsavedAsync(string? problem, TextWriter error, CancellationToken cancellationToken)
    {
        if (problem is not null)
        {
            await error.WriteLineAsync(problem.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
