using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SpecCommand
{
    public const string Detail =
        "Reviews what each function's specification promises: checks for impossible requires lines, empty promises "
        + "and unsupported specification forms, without changing any file. Exits 0 when no unmarked finding is present "
        + "and 1 when an unmarked finding or error is found.";

    private const string FallbackSuggestion = "no stronger promise found; consider confirming examples with 'agni contracts --examples'";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, source.Text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken)
            .ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (checkedFile.HasErrors)
        {
            if (reportPath is not null
                && await SingleFileCommands.TryWriteReportAsync(reportPath, diagnostics.Select(SarifEntry.FromDiagnostic), input.Json, output, error, cancellationToken).ConfigureAwait(false) is int failedWrite)
            {
                return failedWrite;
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

        List<SpecFinding> findings = await InspectAsync(source, tree, cancellationToken).ConfigureAwait(false);
        ReadBackRun readBack = await ReadBack.RunAllAsync(
            ModelConnections.FirstFromEnvironment(),
            tree,
            SpecReport.CollectFunctions(tree).Where(static f => f.Value.Promises.Any()).Select(static f => (f.Key, f.Value)),
            cancellationToken).ConfigureAwait(false);
        findings.AddRange(readBack.Findings);
        if (reportPath is not null)
        {
            IReadOnlyList<SarifEntry> entries = SpecReport.ToSarifEntries(tree, diagnostics, findings);
            if (await SingleFileCommands.TryWriteReportAsync(reportPath, entries, input.Json, output, error, cancellationToken).ConfigureAwait(false) is int failedWrite)
            {
                return failedWrite;
            }
        }

        bool hasOpenFindings = findings.Any(static f => !string.Equals(f.Kind, "not-checked", StringComparison.Ordinal));
        int exitCode = hasOpenFindings ? ExitCodes.Failures : ExitCodes.Success;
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
                w =>
                {
                    w.WriteStartArray("findings");
                    foreach (SpecFinding finding in findings)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", finding.Id);
                        w.WriteString("function", finding.Function);
                        w.WriteString("kind", finding.Kind);
                        w.WriteString("message", finding.Message);
                        if (finding.Suggestion is not null)
                        {
                            w.WriteString("suggestion", finding.Suggestion);
                        }
                        else
                        {
                            w.WriteNull("suggestion");
                        }

                        w.WriteStartArray("inputs");
                        foreach ((string name, string value) in finding.Inputs)
                        {
                            w.WriteStartObject();
                            w.WriteString("name", name);
                            w.WriteString("value", value);
                            w.WriteEndObject();
                        }

                        w.WriteEndArray();
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                },
                cancellationToken).ConfigureAwait(false);
            return exitCode;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(FormatText(tree, findings).AsMemory(), cancellationToken).ConfigureAwait(false);
        await WriteLinesAsync(output, readBack.Lines, cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    private static async Task WriteLinesAsync(TextWriter writer, IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        foreach (string line in lines)
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<List<SpecFinding>> InspectAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        CancellationToken cancellationToken)
    {
        var findings = new List<SpecFinding>();
        int probeIndex = 0;
        foreach ((string name, FunctionSyntax function) in SpecReport.CollectFunctions(tree))
        {
            PromiseSyntax[] promises = [.. function.Promises];
            if (promises.Length == 0)
            {
                continue;
            }

            if (NotCheckedReason(function) is { } reason)
            {
                findings.Add(new SpecFinding(
                    FindingId(name, "not-checked", reason),
                    name,
                    "not-checked",
                    $"{name}: not checked ({reason}).",
                    null,
                    []));
                continue;
            }

            PromiseSyntax[] requires = [.. promises.Where(static p => p.IsRequires && p.Condition is not null)];
            PromiseSyntax[] ensures = [.. promises.Where(static p => !p.IsRequires && p.Condition is not null)];
            if (requires.Length > 0 && await ProbeImpossibleAsync(source, tree, function, requires, ++probeIndex, cancellationToken).ConfigureAwait(false))
            {
                string lines = string.Join("; ", requires.Select(r => "requires " + Formatter.OneLine(tree, r.Condition!)));
                findings.Add(new SpecFinding(
                    FindingId(name, "impossible-requires", lines),
                    name,
                    "impossible-requires",
                    $"{name}: the requires lines can never all be true ({lines}).",
                    "check the conflicting requires lines and parameter range rules",
                    []));
                continue;
            }

            if (ensures.Length > 0 && function.ReturnType is { } returnType
                && await ProbeSaysNothingAsync(source, tree, function, returnType, requires, ensures, ++probeIndex, cancellationToken).ConfigureAwait(false))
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
        }

        return findings;
    }

    private static string? NotCheckedReason(FunctionSyntax function)
    {
        if (function.IsLemma)
        {
            return "lemmas are proof-only";
        }

        if (function.IsAsync)
        {
            return "async functions are not checked";
        }

        if (function.GenericParameters is not null)
        {
            return "generic functions are not checked";
        }

        if (function.IsMutating || function.Parameters.Any(static p => p.Marker is not null))
        {
            return "mut and owned parameters are not checked";
        }

        if (function.Promises.Any(static p => p.Node.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.OldExpression)))
        {
            return "promises using old(...) are not checked";
        }

        return null;
    }

    private static async Task<bool> ProbeImpossibleAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        FunctionSyntax function,
        IReadOnlyList<PromiseSyntax> requires,
        int index,
        CancellationToken cancellationToken)
    {
        string probeName = string.Create(CultureInfo.InvariantCulture, $"agni_probe_{index}");
        string parameters = string.Join(", ", function.Parameters.Select(p => Formatter.OneLine(tree, p.Node)));
        var probe = new StringBuilder();
        probe.Append('\n').Append("fn ").Append(probeName).Append('(').Append(parameters).Append(") -> Int\n");
        foreach (PromiseSyntax req in requires)
        {
            probe.Append("    requires ").Append(Formatter.OneLine(tree, req.Condition!)).Append('\n');
        }

        probe.Append("    ensures false\n{\n    return 0\n}\n");
        return await AllProbeEnsuresProvedAsync(source.Path, source.Text + probe, probeName, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ProbeSaysNothingAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        FunctionSyntax function,
        SyntaxNode returnType,
        IReadOnlyList<PromiseSyntax> requires,
        IReadOnlyList<PromiseSyntax> ensures,
        int index,
        CancellationToken cancellationToken)
    {
        string probeName = string.Create(CultureInfo.InvariantCulture, $"agni_probe_{index}");
        HashSet<string> taken = [.. function.Parameters.Select(p => tree.TextOf(p.Name))];
        string resultParam = "agni_probe_r";
        for (int n = 2; taken.Contains(resultParam); n++)
        {
            resultParam = string.Create(CultureInfo.InvariantCulture, $"agni_probe_r_{n}");
        }

        string returnTypeText = Formatter.OneLine(tree, returnType);
        List<string> parameterTexts = [.. function.Parameters.Select(p => Formatter.OneLine(tree, p.Node)), $"{resultParam}: {returnTypeText}"];
        var probe = new StringBuilder();
        probe.Append('\n').Append("fn ").Append(probeName).Append('(').Append(string.Join(", ", parameterTexts)).Append(") -> ").Append(returnTypeText).Append('\n');
        foreach (PromiseSyntax req in requires)
        {
            probe.Append("    requires ").Append(Formatter.OneLine(tree, req.Condition!)).Append('\n');
        }

        foreach (PromiseSyntax ens in ensures)
        {
            probe.Append("    ensures ").Append(Formatter.OneLine(tree, ens.Condition!)).Append('\n');
        }

        probe.Append("{\n    return ").Append(resultParam).Append("\n}\n");
        return await AllProbeEnsuresProvedAsync(source.Path, source.Text + probe, probeName, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> AllProbeEnsuresProvedAsync(
        string path,
        string probeSource,
        string probeName,
        CancellationToken cancellationToken)
    {
        SyntaxTree probeTree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, probeSource)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedProbe = await ForeignCheck.CheckAsync(probeTree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken)
            .ConfigureAwait(false);
        if (checkedProbe.HasErrors)
        {
            return false;
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedProbe), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await DeepWork.RunAsync(() => Verifier.Verify(program, cancellationToken), cancellationToken).ConfigureAwait(false);
        PromiseVerdict[] probeEnsures = [.. report.Promises.Where(p => string.Equals(p.Function, probeName, StringComparison.Ordinal) && p.Promise.Kind == CorePromiseKind.Ensures)];
        return probeEnsures.Length > 0 && probeEnsures.All(static p => p.Proved && !p.IsBroken && !p.IsBounded);
    }

    private static string FindingId(string function, string kind, string detail)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(function + "\n" + kind + "\n" + detail));
        string shortHex = Convert.ToHexStringLower(hash)[..4];
        return $"{function}-{kind}-{shortHex}";
    }

    private static string FormatText(SyntaxTree tree, IReadOnlyList<SpecFinding> findings)
    {
        var text = new StringBuilder();
        int checkedFunctions = 0;
        foreach ((string name, FunctionSyntax function) in SpecReport.CollectFunctions(tree))
        {
            if (!function.Promises.Any())
            {
                continue;
            }

            checkedFunctions++;
            SpecFinding[] mine = [.. findings.Where(f => string.Equals(f.Function, name, StringComparison.Ordinal))];
            text.Append(name).Append(": ").Append(mine.Length == 0 ? "ok" : string.Create(CultureInfo.InvariantCulture, $"{mine.Length} {(mine.Length == 1 ? "finding" : "findings")}")).Append('\n');
            foreach (SpecFinding finding in mine)
            {
                text.Append("  [").Append(finding.Kind).Append("] ").Append(finding.Message).Append('\n');
                if (!string.IsNullOrWhiteSpace(finding.Suggestion))
                {
                    text.Append("    suggestion: ").Append(finding.Suggestion).Append('\n');
                }
            }
        }

        int impossible = findings.Count(static f => f.Kind == "impossible-requires");
        int weak = findings.Count(static f => f.Kind is "says-nothing" or "wrong-version");
        int gaps = findings.Count(static f => f.Kind is "case-gap" or "field-gap");
        int suggestions = findings.Count(static f => !string.IsNullOrWhiteSpace(f.Suggestion));
        text.Append(CultureInfo.InvariantCulture, $"{checkedFunctions} {(checkedFunctions == 1 ? "function" : "functions")} checked: {impossible} impossible, {weak} weak, {gaps} {(gaps == 1 ? "gap" : "gaps")}; {suggestions} {(suggestions == 1 ? "suggestion" : "suggestions")}.\n");
        return text.ToString();
    }
}
