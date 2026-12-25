using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Lock;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ExampleCommand
{
    public const string ExamplesOption = "--examples";

    public const string AnswerOption = "--answer";

    public const string Detail =
        " With --examples it shows up to 3 example cases for every function with an ensures line, each with an id, its inputs and the result the code gives, "
        + "and asks whether the result is correct. A person answers with --answer, as in '--answer total-1-a3f9=yes,total-2-b421=no'. A yes is saved as an ordinary test "
        + "at the end of the file, so 'agni test' repeats it. A no is flagged with the case shown: the promise allows the result, but the person says it is wrong. "
        + "Saved examples that no longer hold are reported. It gives 1 when an answer is flagged or a saved example fails.";

    private const string Indent = "      ";

    private static readonly UTF8Encoding Utf8NoMark = new(false);

    public static bool Wanted(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Options.ContainsKey(ExamplesOption) || input.Options.ContainsKey(AnswerOption);
    }

    private enum CaseState
    {
        Asked,
        Approved,
        Saved,
        Flagged,
        NotSaved,
    }

    private sealed record CaseReport(ExampleCase Case, CaseState State, string Detail);

    private sealed record FailingExample(string Test, int Line, string Message);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        (Dictionary<string, bool>? answers, IReadOnlyList<string> answerProblems) = ParseAnswers(input.Options.GetValueOrDefault(AnswerOption));
        if (answers is null)
        {
            return await AgniCommandLine.ReportUsageAsync(answerProblems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
        {
            return await ReportErrorsAsync(source.Path, diagnostics, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string baselinePath = Baseline.PathFor(source.Path);
        JsonNode? baselineNode = null;
        (Baseline? parsedBaseline, string? baselineText, Diagnostic? baselineError) = await ApprovalLock.ReadAsync(
            checkedProgram.EntryFile.Tree.File, baselinePath, Path.GetFileName(baselinePath), cancellationToken).ConfigureAwait(false);
        if (parsedBaseline is null && baselineText is not null && answers.Count > 0 && baselineError is null)
        {
            string message = $"Move {Path.GetFileName(baselinePath)} to another name before answering. It contains data from another tool.";
            baselineError = MakeDiagnostic(source, DiagnosticCodes.BaselineUnreadable.Code, message);
        }

        if (baselineError is not null)
        {
            return await ReportContractDiagnosticsAsync(source, [.. diagnostics, baselineError],
                extraMessage: null, writeSummary: true, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (parsedBaseline is not null)
        {
            baselineNode = JsonNode.Parse(baselineText!);
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic>? checkedLock = null;
        if (answers.ContainsValue(false) && parsedBaseline?.ApprovedExamples.Count > 0)
        {
            checkedLock = await ProgramCommands.LockAsync(checkedProgram, program, null, cancellationToken).ConfigureAwait(false);
            if (checkedLock.Any(static d => d.Severity == Severity.Error))
            {
                return await ReportContractDiagnosticsAsync(source, [.. diagnostics, .. checkedLock],
                    extraMessage: null, writeSummary: true, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        IReadOnlyList<ExampleFunction> functions = WithoutApprovedInputs(
            await ExampleCases.MakeAsync(program, cancellationToken).ConfigureAwait(false),
            await SavedTestBodies.ApprovedAsync(source.Path, source.Text.ReplaceLineEndings("\n"), cancellationToken).ConfigureAwait(false));
        var known = functions.SelectMany(static f => f.Cases).ToDictionary(static c => c.Id, StringComparer.Ordinal);
        string[] unknown = [.. answers.Keys.Where(id => !known.ContainsKey(id)).Order(StringComparer.Ordinal)];
        if (unknown.Length > 0)
        {
            string[] changed = [.. unknown.Where(id => IsStaleExampleId(id, known.Keys))];
            if (changed.Length > 0)
            {
                string message = (changed.Length == 1 ? $"The example case changed since it was shown: {changed[0]} is no longer offered" : $"The example cases changed since they were shown: {string.Join(", ", changed)} are no longer offered")
                    + $", so no answer was used. Run --examples again ({CommandHint.Quoted("contracts", source.Path, " --examples")}) and answer with the new ids.";
                Diagnostic diagnostic = MakeDiagnostic(source, DiagnosticCodes.ExampleChanged.Code, message);
                return await ReportContractDiagnosticsAsync(source, [.. diagnostics, diagnostic],
                    extraMessage: message, writeSummary: false, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            string offered = known.Count == 0 ? "This file offers no examples." : "The examples offered are " + string.Join(", ", known.Keys) + ".";
            string problem = $"--answer names {Ids(unknown)} that this file does not offer. {offered} {CommandHint.Run("contracts", source.Path, " --examples")} to see them.";
            return await AgniCommandLine.ReportUsageAsync([problem], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (answers.Count > 0)
        {
            IReadOnlyList<Diagnostic> lockDiagnostics = checkedLock ?? await ProgramCommands.LockAsync(checkedProgram, program, null, cancellationToken).ConfigureAwait(false);
            if (lockDiagnostics.Any(static d => d.Severity == Severity.Error))
            {
                return await ReportContractDiagnosticsAsync(source, [.. diagnostics, .. lockDiagnostics],
                    extraMessage: null, writeSummary: true, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        IReadOnlyList<FailingExample> failing = await FailingAsync(program, cancellationToken).ConfigureAwait(false);
        (Dictionary<string, CaseReport>? reports, Diagnostic? writeError) = await AnswerAsync(source, program, functions, answers, baselinePath, baselineNode, baselineText, cancellationToken).ConfigureAwait(false);
        if (writeError is not null)
        {
            return await ReportContractDiagnosticsAsync(source, [.. diagnostics, writeError],
                extraMessage: null, writeSummary: true, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        int flagged = reports!.Values.Count(static r => r.State is CaseState.Flagged or CaseState.NotSaved);
        int code = flagged == 0 && failing.Count == 0 ? ExitCodes.Success : ExitCodes.Failures;
        if (input.Json)
        {
            await WriteJsonAsync(source.Path, diagnostics, functions, reports, failing, code, output, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(Text(source.Path, functions, reports, failing).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static Diagnostic MakeDiagnostic(SingleFileCommands.SourceInput source, string code, string message) =>
        new(code, Severity.Error, message, new SourceLocation(new SourceFile(source.Path, source.Text), new TextSpan(0, 0)))
        {
            HasPosition = false,
        };

    private static async Task<int> ReportContractDiagnosticsAsync(
        SingleFileCommands.SourceInput source,
        Diagnostic[] diagnostics,
        string? extraMessage,
        bool writeSummary,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "errors", ExitCodes.Failures, diagnostics, [], w =>
            {
                w.WriteBoolean("examples", true);
                if (extraMessage is not null)
                {
                    w.WriteString("message", extraMessage);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            if (writeSummary)
            {
                await error.WriteLineAsync(SingleFileCommands.Summary(source.Path, diagnostics, []).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return ExitCodes.Failures;
    }

    private static string Ids(string[] ids) =>
        ids.Length == 1 ? "the example " + ids[0] : "the examples " + string.Join(", ", ids);

    private static (Dictionary<string, bool>? Answers, IReadOnlyList<string> Problems) ParseAnswers(string? text)
    {
        var answers = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (text is null)
        {
            return (answers, []);
        }

        var problems = new List<string>();
        foreach (string part in text.Split(','))
        {
            string item = part.Trim();
            int equals = item.LastIndexOf('=');
            string id = equals < 0 ? item : item[..equals].Trim();
            string word = equals < 0 ? string.Empty : item[(equals + 1)..].Trim();
            if (id.Length == 0 || word is not ("yes" or "no"))
            {
                problems.Add($"--answer needs answers written as id=yes or id=no, separated by commas, as in --answer total-1-a3f9=yes,total-2-b421=no, but '{item}' was given.");
                continue;
            }

            if (MissesFingerprint(id))
            {
                problems.Add($"--answer names {id}, which is missing its four-character fingerprint: an id needs its fingerprint, like total-1-a3f9 (the function, the case number and the fingerprint). Run 'agni contracts <file> --examples' to see the full ids.");
                continue;
            }

            if (!answers.TryAdd(id, word == "yes"))
            {
                problems.Add($"--answer answers {id} twice; give one answer for each example.");
            }
        }

        return problems.Count > 0 ? (null, problems) : (answers, problems);
    }

    private static bool MissesFingerprint(string id)
    {
        string[] parts = id.Split('-');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 && parts[1].All(char.IsAsciiDigit);
    }

    private static bool IsStaleExampleId(string id, IEnumerable<string> offered)
    {
        int lastDash = id.LastIndexOf('-');
        if (lastDash <= 0)
        {
            return false;
        }

        string prefix = id[..lastDash];
        if (offered.Any(k => k.LastIndexOf('-') > 0 && prefix == k[..k.LastIndexOf('-')]))
        {
            return true;
        }

        string hex = id[(lastDash + 1)..];
        if (hex.Length != 4 || !hex.All(char.IsAsciiHexDigitLower))
        {
            return false;
        }

        int numberDash = prefix.LastIndexOf('-');
        if (numberDash <= 0)
        {
            return false;
        }

        string fn = prefix[..numberDash];
        string numberText = prefix[(numberDash + 1)..];
        return int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number >= 1 && number <= ExampleCases.PerFunction
            && IsExampleFunctionName(fn);
    }

    private static bool IsExampleFunctionName(string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return IsSnakeName(name);
        }

        string owner = name[..dot];
        string member = name[(dot + 1)..];
        return owner.Length > 0
            && char.IsAsciiLetterUpper(owner[0])
            && owner.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && IsSnakeName(member);
    }

    private static bool IsSnakeName(string name) =>
        name.Length > 0
        && (char.IsAsciiLetterLower(name[0]) || name[0] == '_')
        && name.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static async Task<IReadOnlyList<FailingExample>> FailingAsync(
        CoreProgram program, CancellationToken cancellationToken)
    {
        var failing = new List<FailingExample>();
        foreach (CoreFunction test in program.Tests.Where(t => program.SourceAt(t.Span) == program.Source))
        {
            if (!SavedTestBodies.TryParseApprovedExample(test.Name, out _))
            {
                continue;
            }

            CoreRunResult run = await CoreInterpreter
                .RunTestAsync(program, test.Name, TextWriter.Null, new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget }, cancellationToken)
                .ConfigureAwait(false);
            if (run.Outcome != CoreRunOutcome.Finished)
            {
                failing.Add(new FailingExample(test.Name, program.PositionAt(test.NameSpan.Start, test.NameSpan).Line, (run.StopMessage ?? "The test did not finish.").TrimEnd('\n')));
            }
        }

        return failing;
    }

    internal const string AllInputsApproved = "each input it was given already has an approved example; an approved example that no longer holds is listed under FAILING";

    private static List<ExampleFunction> WithoutApprovedInputs(
        IReadOnlyList<ExampleFunction> functions, HashSet<(string Function, string Body, string Fingerprint)> approved)
    {
        var kept = new List<ExampleFunction>(functions.Count);
        foreach (ExampleFunction function in functions)
        {
            ExampleCase[] cases = [.. function.Cases.Where(example => !HasOtherApprovedResult(example, approved))];
            kept.Add(cases.Length == function.Cases.Count ? function
                : function with { Cases = cases, Reason = cases.Length == 0 ? AllInputsApproved : function.Reason });
        }

        return kept;
    }

    private static bool HasOtherApprovedResult(ExampleCase example, HashSet<(string Function, string Body, string Fingerprint)> approved)
    {
        string block = SavedTestBodies.Block(example.TestBody);
        string ending = example.TestResult + "\n}";
        if (!block.EndsWith(ending, StringComparison.Ordinal))
        {
            return false;
        }

        string prefix = block[..^ending.Length];
        return approved.Any(a => string.Equals(a.Function, example.Function, StringComparison.Ordinal)
            && !string.Equals(a.Body, block, StringComparison.Ordinal)
            && a.Body.StartsWith(prefix, StringComparison.Ordinal)
            && a.Body.EndsWith("\n}", StringComparison.Ordinal)
            && a.Body.IndexOf('\n', prefix.Length) == a.Body.Length - 2);
    }

    private static bool IsSameResult(JsonNode? entry, ExampleCase example)
    {
        if (entry?["function"]?.GetValue<string>() != example.Function)
        {
            return false;
        }

        return entry["reading"]?.GetValue<string>() == example.Reading
            || entry["result"] is JsonValue result && result.TryGetValue(out string? value) && value == example.Result
            && entry["inputs"] is JsonArray inputs
            && inputs.Select(static input => (input as JsonObject)?["text"] is JsonValue text && text.TryGetValue(out string? stored) ? stored : null)
                .SequenceEqual(example.Inputs.Select(static input => input.Text), StringComparer.Ordinal);
    }

    private static bool IsRejectedCase(JsonNode? entry, ExampleCase example) =>
        IsSameResult(entry, example) && entry?["fingerprint"]?.GetValue<string>() == example.Id[^4..];

    private static async Task<(Dictionary<string, CaseReport>? Reports, Diagnostic? Error)> AnswerAsync(
        SingleFileCommands.SourceInput source,
        CoreProgram program,
        IReadOnlyList<ExampleFunction> functions,
        Dictionary<string, bool> answers,
        string baselinePath,
        JsonNode? baseline,
        string? baselineText,
        CancellationToken cancellationToken)
    {
        var reports = new Dictionary<string, CaseReport>(StringComparer.Ordinal);
        var taken = new HashSet<string>(program.Tests.Select(static t => t.Name), StringComparer.Ordinal);
        string text = source.Text.ReplaceLineEndings("\n");
        string original = text;
        HashSet<(string Function, string Body, string Fingerprint)> existing = await SavedTestBodies.ApprovedAsync(source.Path, text, cancellationToken).ConfigureAwait(false);
        JsonArray rejected = baseline?["rejectedExamples"] as JsonArray ?? new JsonArray();
        JsonObject approvedTests = baseline?["approvedExamples"] as JsonObject ?? new JsonObject();
        var retire = new HashSet<string>(StringComparer.Ordinal);
        var savedCases = new List<ExampleCase>();
        bool changed = false;
        foreach (ExampleCase example in functions.SelectMany(static f => f.Cases))
        {
            string fingerprint = example.Id[^4..];
            string block = SavedTestBodies.Block(example.TestBody);
            bool approved = existing.Contains((example.Function, block, fingerprint));
            if (!answers.TryGetValue(example.Id, out bool yes))
            {
                reports[example.Id] = new CaseReport(example, rejected.Any(r => IsRejectedCase(r, example)) ? CaseState.Flagged : approved ? CaseState.Approved : CaseState.Asked, string.Empty);
                continue;
            }

            if (!yes)
            {
                SyntaxTree tree = Parser.Parse(new SourceFile(source.Path, original));
                SyntaxTree generated = Parser.Parse(new SourceFile(source.Path, SavedTestBodies.AppendApproved(
                    string.Empty, ExampleCases.TestName(example.Function, 1), example.TestBody, fingerprint)));
                string contract = SavedTestBodies.ApprovedTests(generated).Single().Contract;
                foreach (var test in SavedTestBodies.ApprovedTests(tree).Where(t => t.Function == example.Function && t.Contract == contract))
                {
                    retire.Add(test.Name);
                    changed |= approvedTests.Remove(test.Name);
                }

                if (!rejected.Any(r => IsRejectedCase(r, example)))
                {
                    rejected.Add(new JsonObject { ["function"] = example.Function, ["reading"] = example.Reading, ["inputs"] = JsonSerializer.SerializeToNode(example.Inputs.Select(static i => new { name = i.Name, text = i.Text })), ["result"] = example.Result, ["fingerprint"] = fingerprint });
                    changed = true;
                }

                reports[example.Id] = new CaseReport(example, CaseState.Flagged, string.Empty);
                continue;
            }

            if (approved)
            {
                reports[example.Id] = new CaseReport(example, CaseState.Approved, string.Empty);
                continue;
            }

            string name = FreeName(example.Function, taken);
            string candidate = SavedTestBodies.AppendApproved(text, name, example.TestBody, fingerprint);
            string? problem = await HoldsAsync(source.Path, candidate, name, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                reports[example.Id] = new CaseReport(example, CaseState.NotSaved, problem);
                continue;
            }

            text = candidate;
            taken.Add(name);
            existing.Add((example.Function, block, fingerprint));
            savedCases.Add(example);
            reports[example.Id] = new CaseReport(example, CaseState.Saved, name);
        }

        byte[]? retiredBytes = null;
        if (retire.Count > 0)
        {
            foreach (string linkedPath in Baseline.PathsFor(source.Path).Where(path => path != baselinePath))
            {
                var file = new SourceFile(source.Path, source.Text);
                (Baseline? linked, _, Diagnostic? error) = await ApprovalLock.ReadAsync(
                    file, linkedPath, ApprovalLock.BaselineName(linkedPath, linked: true), cancellationToken).ConfigureAwait(false);
                if (error is not null)
                {
                    return (null, error);
                }

                if (linked is not null && retire.Any(linked.ApprovedExamples.ContainsKey))
                {
                    return (null, MakeDiagnostic(source, DiagnosticCodes.PromiseChangedSinceApproval.Code,
                        "A linked approval file still records this test. A person must remove the test and approve the file again with contracts --approve."));
                }
            }

            string written = SavedTestBodies.Written(source.Text, original, text);
            text = SavedTestBodies.RemoveApproved(Parser.Parse(new SourceFile(source.Path, written)), retire);
            retiredBytes = SourceBytes(source, text);
        }

        if (retiredBytes is not null || !string.Equals(text, original, StringComparison.Ordinal))
        {
            Diagnostic? sourceWriteError = await WriteSavedExamplesAsync(source, original, text, savedCases, reports, retiredBytes, cancellationToken).ConfigureAwait(false);
            if (sourceWriteError is not null)
            {
                return (null, sourceWriteError);
            }
        }

        if (answers.ContainsValue(true))
        {
            string savedText = await File.ReadAllTextAsync(source.Path, cancellationToken).ConfigureAwait(false);
            var tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, savedText)), cancellationToken).ConfigureAwait(false);
            foreach (CaseReport report in reports.Values.Where(r => answers.GetValueOrDefault(r.Case.Id)
                && r.State is CaseState.Saved or CaseState.Approved))
            {
                ExampleCase example = report.Case;
                var test = SavedTestBodies.ApprovedTests(tree).FirstOrDefault(t => t.Function == example.Function
                    && t.Body == SavedTestBodies.Block(example.TestBody) && t.Fingerprint == example.Id[^4..]);
                if (test.Name is null)
                {
                    return (null, MakeDiagnostic(source, DiagnosticCodes.ExampleChanged.Code,
                        "The saved example changed while Agni was recording it. Run the command again."));
                }

                if (!approvedTests.ContainsKey(test.Name))
                {
                    approvedTests.Add(test.Name, test.Contract);
                    changed = true;
                }

                foreach (JsonNode? rejection in rejected.Where(r => IsSameResult(r, example)).ToArray())
                {
                    rejected.Remove(rejection);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            baseline ??= new JsonObject
            {
                ["sheetVersion"] = ContractSheet.SheetVersion,
                ["examplesOnly"] = true,
                ["functions"] = new JsonArray(),
                ["foreign"] = new JsonArray(),
                ["assumptionCount"] = 0,
            };
            baseline["rejectedExamples"] = rejected.DeepClone();
            baseline["approvedExamples"] = approvedTests.DeepClone();
            try
            {
                await Baseline.WriteTextAtomicallyAsync(baselinePath, baseline.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n",
                    baselineText, retiredBytes is null ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                string message = $"The baseline {Path.GetFileName(baselinePath)} could not be written ({exception.Message}), so the example answer could not be recorded.";
                if (retiredBytes is not null)
                {
                    try
                    {
                        await SavedTestBodies.ReplaceAsync(source.Path, retiredBytes, source.Bytes, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                    {
                        message += $" Restore the approved test in {Path.GetFileName(source.Path)} before trying again ({restoreError.Message}).";
                    }
                }

                return (null, MakeDiagnostic(source, DiagnosticCodes.BaselineUnreadable.Code, message));
            }
        }

        return (reports, null);
    }

    private static byte[] SourceBytes(SingleFileCommands.SourceInput source, string text) =>
        source.HasByteOrderMark ? [0xEF, 0xBB, 0xBF, .. Utf8NoMark.GetBytes(text)] : Utf8NoMark.GetBytes(text);

    private static async Task<Diagnostic?> WriteSavedExamplesAsync(
        SingleFileCommands.SourceInput source,
        string original,
        string appendedText,
        List<ExampleCase> savedCases,
        Dictionary<string, CaseReport> reports,
        byte[]? retiredBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            byte[] nowBytes = await File.ReadAllBytesAsync(source.Path, cancellationToken).ConfigureAwait(false);
            byte[]? targetBytes;
            byte[] basedOn;
            if (nowBytes.AsSpan().SequenceEqual(source.Bytes))
            {
                targetBytes = retiredBytes ?? SourceBytes(source, SavedTestBodies.Written(source.Text, original, appendedText));
                basedOn = source.Bytes;
            }
            else
            {
                if (retiredBytes is not null)
                {
                    throw new SavedTestBodies.SourceChangedException(source.Path);
                }

                (byte[]? mergedBytes, string? mergedFrom, Diagnostic? mergeError) = await MergeConcurrentEditAsync(source, nowBytes, savedCases, reports, cancellationToken).ConfigureAwait(false);
                if (mergeError is not null)
                {
                    return mergeError;
                }

                targetBytes = mergedBytes;
                basedOn = mergedFrom is null ? [] : nowBytes;
            }

            if (targetBytes is not null)
            {
                await SavedTestBodies.ReplaceAsync(source.Path, basedOn, targetBytes, cancellationToken).ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return MakeDiagnostic(source, DiagnosticCodes.ExampleChanged.Code,
                $"The approved example could not be written to '{ShownPaths.Slashes(source.Path)}' ({exception.Message}).");
        }
    }

    private static async Task<(byte[]? Bytes, string? BasedOn, Diagnostic? Error)> MergeConcurrentEditAsync(
        SingleFileCommands.SourceInput originalSource,
        byte[] nowBytes,
        List<ExampleCase> savedCases,
        Dictionary<string, CaseReport> reports,
        CancellationToken cancellationToken)
    {
        SingleFileCommands.SourceInput nowSource;
        try
        {
            nowSource = new SingleFileCommands.SourceInput(originalSource.Path, nowBytes);
        }
        catch (DecoderFallbackException)
        {
            return (null, null, MakeDiagnostic(originalSource, DiagnosticCodes.ExampleChanged.Code,
                $"'{ShownPaths.Slashes(originalSource.Path)}' changed while saving example answers and is not valid UTF-8, so no answer was saved."));
        }

        CheckedProgram nowChecked = await ProgramCommands.LoadAsync(originalSource.Path, nowSource.Text, cancellationToken).ConfigureAwait(false);
        if (nowChecked.HasErrors)
        {
            return (null, null, MakeDiagnostic(originalSource, DiagnosticCodes.ExampleChanged.Code,
                $"'{ShownPaths.Slashes(originalSource.Path)}' changed while saving example answers and now has errors, so no answer was saved. Run --examples again."));
        }

        CoreProgram nowProgram = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(nowChecked), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic> lockDiagnostics = await ProgramCommands.LockAsync(nowChecked, nowProgram, null, cancellationToken).ConfigureAwait(false);
        if (lockDiagnostics.FirstOrDefault(static d => d.Severity == Severity.Error) is { } lockError)
        {
            return (null, null, lockError);
        }

        IReadOnlyList<ExampleFunction> nowFunctions = await ExampleCases.MakeAsync(nowProgram, cancellationToken).ConfigureAwait(false);
        var nowKnown = nowFunctions.SelectMany(static f => f.Cases).ToDictionary(static c => c.Id, StringComparer.Ordinal);
        foreach (ExampleCase example in savedCases)
        {
            if (!nowKnown.TryGetValue(example.Id, out ExampleCase? current)
                || current.Function != example.Function
                || current.TestBody != example.TestBody)
            {
                return (null, null, MakeDiagnostic(originalSource, DiagnosticCodes.ExampleChanged.Code,
                    $"The example case changed while saving answers: {example.Id} is no longer offered, so no answer was used. Run --examples again ({CommandHint.Quoted("contracts", originalSource.Path, " --examples")}) and answer with the new ids."));
            }
        }

        var nowTaken = new HashSet<string>(nowProgram.Tests.Select(static t => t.Name), StringComparer.Ordinal);
        string nowOriginal = nowSource.Text.ReplaceLineEndings("\n");
        string nowText = nowOriginal;
        HashSet<(string Function, string Body, string Fingerprint)> nowExisting = await SavedTestBodies.ApprovedAsync(originalSource.Path, nowOriginal, cancellationToken).ConfigureAwait(false);
        foreach (ExampleCase example in savedCases)
        {
            string fingerprint = example.Id[^4..];
            string block = SavedTestBodies.Block(example.TestBody);
            if (nowExisting.Contains((example.Function, block, fingerprint)))
            {
                reports[example.Id] = new CaseReport(example, CaseState.Approved, string.Empty);
                continue;
            }

            string name = FreeName(example.Function, nowTaken);
            string candidate = SavedTestBodies.AppendApproved(nowText, name, example.TestBody, fingerprint);
            string? problem = await HoldsAsync(originalSource.Path, candidate, name, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                reports[example.Id] = new CaseReport(example, CaseState.NotSaved, problem);
                continue;
            }

            nowText = candidate;
            nowTaken.Add(name);
            nowExisting.Add((example.Function, block, fingerprint));
            reports[example.Id] = new CaseReport(example, CaseState.Saved, name);
        }

        if (string.Equals(nowText, nowOriginal, StringComparison.Ordinal))
        {
            return (null, null, null);
        }

        byte[] mark = nowSource.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
        string written = SavedTestBodies.Written(nowSource.Text, nowOriginal, nowText);
        return ([.. mark, .. Utf8NoMark.GetBytes(written)], nowSource.Text, null);
    }

    private static string FreeName(string function, HashSet<string> taken)
    {
        int number = 1;
        while (taken.Contains(ExampleCases.TestName(function, number)))
        {
            number++;
        }

        return ExampleCases.TestName(function, number);
    }

    private static async Task<string?> HoldsAsync(string path, string text, string name, CancellationToken cancellationToken)
    {
        CheckedProgram checkedProgram = await ProgramCommands.LoadAsync(path, text, cancellationToken).ConfigureAwait(false);
        if (checkedProgram.HasErrors)
        {
            string[] uses = GeneratedTestCommand.MissingTestUses(checkedProgram);
            if (uses.Length > 0)
            {
                return GeneratedTestCommand.MissingTestUsesMessage(uses);
            }

            Diagnostic first = checkedProgram.AllDiagnostics.First(static d => d.Severity == Severity.Error);
            return "the test Agni wrote for it does not compile (" + first.Code + "), so it was not saved; this is a bug in agni, please report it";
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic> lockDiagnostics = await ProgramCommands.LockAsync(checkedProgram, program, null, cancellationToken).ConfigureAwait(false);
        if (lockDiagnostics.FirstOrDefault(static d => d.Severity == Severity.Error) is { } lockError)
        {
            return $"the approval lock refused the updated file ({lockError.Code}: {lockError.Message})";
        }

        CoreRunResult run = await CoreInterpreter
            .RunTestAsync(program, name, TextWriter.Null, new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget }, cancellationToken)
            .ConfigureAwait(false);
        return run.Outcome == CoreRunOutcome.Finished
            ? null
            : "the test Agni wrote for it did not pass when run, so it was not saved; this is a bug in agni, please report it";
    }

    private static IEnumerable<string> Ensures(ExampleFunction function) =>
        function.Promises.Where(static p => p.StartsWith("ensures ", StringComparison.Ordinal));

    private static string Text(string path, IReadOnlyList<ExampleFunction> functions, Dictionary<string, CaseReport> reports, IReadOnlyList<FailingExample> failing)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Examples for {ShownPaths.Slashes(path)} (seed {ExampleCases.Seed}). Answer with --answer id=yes or id=no, separated by commas.\n");
        foreach (ExampleFunction function in functions)
        {
            text.Append('\n');
            if (function.Cases.Count == 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"NO EXAMPLES {function.Name}: {function.Reason}\n");
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $"{function.Name}  ({string.Join("; ", function.Promises)})\n");
            foreach (ExampleCase example in function.Cases)
            {
                CaseReport report = reports[example.Id];
                string inputs = example.Inputs.Count == 0 ? "no inputs" : string.Join(", ", example.Inputs.Select(static i => i.Name + " = " + i.Text));
                text.Append(CultureInfo.InvariantCulture, $"  {Word(report.State),-11} {example.Id}  {inputs} gives {example.Result}");
                text.Append(report.State switch
                {
                    CaseState.Asked => ": correct?",
                    CaseState.Approved => " (approved, saved as a test)",
                    CaseState.Saved => $"\n{Indent}saved as the test \"{report.Detail}\" at the end of {ShownPaths.Slashes(path)}; 'agni test' repeats it",
                    CaseState.Flagged => "\n" + Indent + FlagMessage(function, example).Replace("\n", "\n" + Indent, StringComparison.Ordinal) + report.Detail,
                    _ => "\n" + Indent + "not saved: " + report.Detail,
                });
                text.Append('\n');
            }
        }

        foreach (FailingExample example in failing)
        {
            text.Append('\n').Append(CultureInfo.InvariantCulture, $"FAILING     the approved example \"{example.Test}\" ({ShownPaths.Slashes(path)}:{example.Line}) no longer holds\n");
            foreach (string line in example.Message.Split('\n'))
            {
                text.Append(Indent).Append(line).Append('\n');
            }

            text.Append(Indent).Append("A person approved this result. Put the code back so it gives the approved result, or ask a person to review the change.\n");
        }

        int total = reports.Count;
        int asked = reports.Values.Count(static r => r.State == CaseState.Asked);
        int approved = reports.Values.Count(static r => r.State is CaseState.Approved or CaseState.Saved);
        int flagged = reports.Values.Count(static r => r.State is CaseState.Flagged or CaseState.NotSaved);
        text.Append('\n').Append(CultureInfo.InvariantCulture,
            $"Result: {total} examples, {approved} approved, {flagged} flagged, {asked} waiting for an answer; {failing.Count} approved example{(failing.Count == 1 ? string.Empty : "s")} failing");
        return text.ToString();
    }

    private static string Word(CaseState state) => state switch
    {
        CaseState.Asked => "ASK",
        CaseState.Approved => "APPROVED",
        CaseState.Saved => "SAVED",
        CaseState.Flagged => "FLAGGED",
        _ => "NOT SAVED",
    };

    private static string FlagMessage(ExampleFunction function, ExampleCase example)
    {
        string[] ensures = [.. Ensures(function)];
        string promise = ensures.Length == 1 ? "its promise '" + ensures[0] + "'" : "its promises '" + string.Join("' and '", ensures) + "'";
        return $"You answered no, but the code gives {example.Result} and {promise} allow{(ensures.Length == 1 ? "s" : string.Empty)} it, so your answer and the promise disagree.\n"
            + $"Either the promise is too weak to rule out this result (then correct the promise so it does, and the code with it), or the answer is mistaken.";
    }

    private static async Task<int> ReportErrorsAsync(
        string path, Diagnostic[] diagnostics, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", path, "errors", ExitCodes.Failures, diagnostics, [], static w => w.WriteBoolean("examples", true), cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync((SingleFileCommands.Summary(path, diagnostics, []) + " No examples are shown until the file has no errors.").AsMemory(), cancellationToken)
                .ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task WriteJsonAsync(
        string path,
        Diagnostic[] diagnostics,
        IReadOnlyList<ExampleFunction> functions,
        Dictionary<string, CaseReport> reports,
        IReadOnlyList<FailingExample> failing,
        int code,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string status = code == ExitCodes.Success ? "examples" : "flagged";
        await SingleFileCommands.WriteJsonAsync(output, "contracts", path, status, code, diagnostics, [], w =>
        {
            w.WriteBoolean("examples", true);
            w.WriteNumber("seed", ExampleCases.Seed);
            w.WriteStartArray("functions");
            foreach (ExampleFunction function in functions)
            {
                WriteFunction(w, path, function, reports);
            }

            w.WriteEndArray();
            w.WriteStartArray("failingExamples");
            foreach (FailingExample example in failing)
            {
                w.WriteStartObject();
                w.WriteString("test", example.Test);
                w.WriteString("file", ShownPaths.Source(path));
                w.WriteNumber("line", example.Line);
                w.WriteString("message", example.Message);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteFunction(Utf8JsonWriter w, string path, ExampleFunction function, Dictionary<string, CaseReport> reports)
    {
        w.WriteStartObject();
        w.WriteString("name", function.Name);
        w.WriteString("file", ShownPaths.Source(path));
        w.WriteStartArray("promises");
        foreach (string promise in function.Promises)
        {
            w.WriteStringValue(promise);
        }

        w.WriteEndArray();
        if (function.Cases.Count == 0)
        {
            w.WriteString("reason", function.Reason);
        }

        w.WriteStartArray("cases");
        foreach (ExampleCase example in function.Cases)
        {
            CaseReport report = reports[example.Id];
            w.WriteStartObject();
            w.WriteString("id", example.Id);
            w.WriteString("file", ShownPaths.Source(path));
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
            w.WriteString("reading", example.Reading);
            w.WriteString("state", report.State switch
            {
                CaseState.Asked => "asked",
                CaseState.Approved => "approved",
                CaseState.Saved => "saved",
                CaseState.Flagged => "flagged",
                _ => "not-saved",
            });
            if (report.State == CaseState.Saved)
            {
                w.WriteString("savedTest", report.Detail);
            }

            if (report.State == CaseState.Flagged)
            {
                w.WriteString("message", FlagMessage(function, example).Replace('\n', ' ') + report.Detail);
            }

            if (report.State == CaseState.NotSaved)
            {
                w.WriteString("reason", report.Detail);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }
}
