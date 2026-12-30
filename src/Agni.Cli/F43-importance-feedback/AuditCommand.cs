using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class AuditCommand
{
    public const string StabilityOption = "--stability";

    public static OptionInfo Stability { get; } =
        new(StabilityOption, null, "verify again with 3 extra order seeds and report fragile promises and checks");

    public const string Detail =
        "Lists the promises waiting for re-review, the important approvals, every .NET binding and the nullability facts trusted for it, "
        + "every ?? proof hole, every promise accepted below Proved, every call that relies on an unproved promise, and what Agni itself trusts. "
        + "Promises added by agni assist wait in the baseline until a person runs agni contracts --approve. "
        + "When a broken promise stopped a program run with 'agni run', the promise is flagged in "
        + "name.baseline.json, and the flag stays until a person clears it with 'agni contracts name.agni --clear <function>'. It gives 0 when "
        + "nothing waits and 1 when a promise waits, the baseline cannot be used or the file has errors. Never clear a flag yourself: only a person does, with --clear. "
        + "With --stops <file> it first reads the stop report a compiled program wrote while the environment variable AGNI_STOP_REPORT named that file, "
        + "and flags each promise whose stop came from this program, exactly as 'agni run' does; the stop report itself is never changed. "
        + "With --stability it also verifies the file with 3 extra order seeds (1, 2 and 3) and reports any promise or check whose verdict differs between orders as fragile, exiting with 1 when one is found.";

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
        string sourcePath = source.Path;
        bool json = input.Json;
        bool wantsStability = input.Options.ContainsKey(StabilityOption);
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        string? stopsPath = input.Options.GetValueOrDefault(StopReportImport.Option);
        StopImport? stops = null;
        if (stopsPath is not null)
        {
            string? problem = StopReportImport.UsageProblem(stopsPath);
            if (problem is null)
            {
                (stops, problem) = await StopReportImport.ImportAsync(checkedProgram, stopsPath, cancellationToken).ConfigureAwait(false);
            }

            if (problem is not null || stops is null)
            {
                return await AgniCommandLine.ReportUsageAsync([problem ?? $"The stop report '{ShownPaths.Slashes(stopsPath)}' could not be read."], json, output, error, cancellationToken).ConfigureAwait(false);
            }

            if (!json)
            {
                await output.WriteLineAsync(stops.Summary().AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        string path = Baseline.PathFor(sourcePath);
        string name = Path.GetFileName(path);
        string baselineName = ApprovalLock.BaselineName(path, Baseline.PathsFor(sourcePath).Count > 1);
        (Baseline? baseline, _, Diagnostic? baselineError) = await ApprovalLock.ReadAsync(
            checkedProgram.EntryFile.Tree.File, path, baselineName, cancellationToken).ConfigureAwait(false);
        if (baselineError is not null)
        {
            if (reportPath is not null)
            {
                await SingleFileCommands.WriteReportAsync(reportPath, [SarifEntry.FromDiagnostic(baselineError) with { HasPosition = true }], cancellationToken).ConfigureAwait(false);
            }

            if (!json)
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, [baselineError], [], cancellationToken).ConfigureAwait(false);
                return ExitCodes.Failures;
            }

            return await WriteAsync(sourcePath, path, "errors", ExitCodes.Failures, [], [baselineError], [], string.Empty, null, json, output, error, cancellationToken, stops: stops)
                .ConfigureAwait(false);
        }

        (string status, int code, IReadOnlyList<ReReviewFlag> flags, string header) = FlagsPart(sourcePath, name, baseline);
        if (baseline?.AssistReview.Count > 0)
        {
            status = "waiting";
            code = ExitCodes.Failures;
            header = (header.Length == 0 ? string.Empty : header + "\n")
                + string.Join("\n", baseline.AssistReview.Select(static item => "  " + item.Display))
                + $"\nA person reviews these promises, then runs {CommandHint.Quoted("contracts", sourcePath, " --approve")}.";
        }

        (AuditLists? lists, IReadOnlyList<Diagnostic> errors) = await AuditReport
            .CollectAsync(checkedProgram, baseline, cancellationToken).ConfigureAwait(false);
        if (reportPath is not null)
        {
            IReadOnlyList<SarifEntry> entries = baseline is null ? [] : await DeepWork.RunAsync(() => ToSarifEntries(source, baseline), cancellationToken).ConfigureAwait(false);
            await SingleFileCommands.WriteReportAsync(reportPath, entries.Concat(errors.Select(SarifEntry.FromDiagnostic)), cancellationToken).ConfigureAwait(false);
        }

        if (lists is null)
        {
            return await WriteSourceErrorsAsync(sourcePath, path, flags, header, errors, json, output, error, baseline, stops, wantsStability, cancellationToken).ConfigureAwait(false);
        }

        Diagnostic[] warnings = [.. errors.Where(static d => d.Severity == Severity.Warning)];
        if (warnings.Length > 0)
        {
            status = "waiting";
            code = ExitCodes.Failures;
            header = (header.Length == 0 || baseline?.Flags.Count == 0 && baseline.AssistReview.Count == 0 ? string.Empty : header + "\n")
                + string.Join("\n", warnings.Select(d => d.Location.File == checkedProgram.EntryFile.Tree.File ? d.Message : ShownPaths.Diagnostic(d.Location.File.Path) + ": " + d.Message));
        }

        Diagnostic[] approvalErrors = [.. errors.Where(static d => d.Severity == Severity.Error)];
        if (approvalErrors.Length > 0)
        {
            if (status == "clear")
            {
                header = string.Empty;
            }

            status = "errors";
            code = ExitCodes.Failures;
            if (!json)
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, approvalErrors, [], cancellationToken).ConfigureAwait(false);
            }
        }

        if (lists.LibraryChanges.Count > 0)
        {
            header = "Library promises changed, and a person reviews them." + (status == "clear" || header.Length == 0 ? string.Empty : "\n" + header);
        }

        string text = AuditReport.AppendLists(header, lists);
        if (baseline?.LastApproval is { } lastApproval)
        {
            text = text.TrimEnd('\n') + "\n" + lastApproval.Display + ".";
        }

        if (lists.LibraryChanges.Count > 0)
        {
            code = ExitCodes.Failures;
            status = status is "waiting" or "errors" ? status : "library-assumptions-changed";
        }

        CoreProgram? program = null;
        StabilityReport? stability = null;
        if (wantsStability)
        {
            (program, stability) = await StabilityAsync(checkedProgram, cancellationToken).ConfigureAwait(false);
            if (stability is not null)
            {
                text = text.TrimEnd('\n') + "\n" + FormatStability(stability);
                if (!stability.IsStable)
                {
                    code = ExitCodes.Failures;
                    if (status is not ("waiting" or "errors"))
                    {
                        status = "fragile";
                    }
                }
            }
        }

        return await WriteAsync(sourcePath, path, status, code, flags, errors, [], text, lists, json, output, error, cancellationToken, baseline, stops, program, stability)
            .ConfigureAwait(false);
    }

    private static async Task<(CoreProgram? Program, StabilityReport? Report)> StabilityAsync(CheckedProgram checkedProgram, CancellationToken cancellationToken)
    {
        if (checkedProgram.HasErrors)
        {
            return (null, null);
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        StabilityReport report = await StabilityVerifier.CheckAsync(program, cancellationToken).ConfigureAwait(false);
        return (program, report);
    }

    private static string FormatStability(StabilityReport stability)
    {
        string seeds = string.Join(", ", stability.Seeds.Select(static s => s.ToString(CultureInfo.InvariantCulture)));
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"Stability (seeds {seeds}): {stability.FragilePromiseCount} of {stability.PromiseCount} {(stability.PromiseCount == 1 ? "promise" : "promises")} fragile; {stability.FragileCheckCount} of {stability.CheckCount} {(stability.CheckCount == 1 ? "check" : "checks")} fragile.");
        foreach (StabilityItem item in stability.Fragile)
        {
            text.Append('\n');
            text.Append(CultureInfo.InvariantCulture,
                $"  fragile  {item.Function}  {item.Text} (Proved in {item.ProvedOrders} of {stability.Seeds.Count} orders)\n");
            text.Append("           ");
            text.Append(string.Join(", ", item.Verdicts.Select(static v =>
                "seed " + v.Seed.ToString(CultureInfo.InvariantCulture) + ": " + v.Verdict)));
        }

        return text.ToString();
    }

    private static void WriteStabilityJson(Utf8JsonWriter writer, CoreProgram program, StabilityReport stability)
    {
        writer.WriteStartObject("stability");
        writer.WriteStartArray("seeds");
        foreach (int seed in stability.Seeds)
        {
            writer.WriteNumberValue(seed);
        }

        writer.WriteEndArray();
        writer.WriteBoolean("stable", stability.IsStable);
        writer.WriteNumber("promises", stability.PromiseCount);
        writer.WriteNumber("fragilePromises", stability.FragilePromiseCount);
        writer.WriteNumber("checks", stability.CheckCount);
        writer.WriteNumber("fragileChecks", stability.FragileCheckCount);
        writer.WriteNumber("fragileCount", stability.Fragile.Count);
        writer.WriteStartArray("fragile");
        foreach (StabilityItem item in stability.Fragile)
        {
            writer.WriteStartObject();
            writer.WriteString("function", item.Function);
            writer.WriteString("id", item.RawFunction.StartsWith("test \"", StringComparison.Ordinal) ? item.RawFunction : VerifyCommand.StableId(program, item.RawFunction));
            writer.WriteString("kind", item.Kind);
            writer.WriteString("text", item.Text);
            writer.WriteNumber("line", item.Line);
            writer.WriteNumber("column", item.Column);
            writer.WriteNumber("provedOrders", item.ProvedOrders);
            writer.WriteNumber("totalOrders", stability.Seeds.Count);
            writer.WriteStartArray("verdicts");
            foreach (SeedVerdict verdict in item.Verdicts)
            {
                writer.WriteStartObject();
                writer.WriteNumber("seed", verdict.Seed);
                writer.WriteString("verdict", verdict.Verdict);
                writer.WriteString("reason", verdict.Reason);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static (string Status, int Code, IReadOnlyList<ReReviewFlag> Flags, string Header) FlagsPart(string sourcePath, string name, Baseline? baseline)
    {
        if (baseline is null)
        {
            return ("no-baseline", ExitCodes.Success, [],
                $"{ShownPaths.Slashes(sourcePath)} has no baseline ({name}), so nothing is approved yet and no promise waits for re-review.");
        }

        string namesText = string.Join("\n", baseline.Important.Select(f => f + ": " + (baseline.Approvals.TryGetValue(f, out var names) && names.Count > 0 ? string.Join(", ", names) + $" ({ApprovalStamp.NotChecked})" : "no names")));
        if (baseline.Flags.Count == 0)
        {
            string header = baseline.AssistReview.Count == 0
                ? $"No promise of {ShownPaths.Slashes(sourcePath)} waits for re-review." + (namesText.Length == 0 ? string.Empty : "\n" + namesText)
                : namesText;
            return ("clear", ExitCodes.Success, [], header);
        }

        var text = new StringBuilder(namesText.Length == 0 ? string.Empty : namesText + "\n");
        text.Append(CultureInfo.InvariantCulture, $"Waiting for re-review in {name}: {Count(baseline.Flags.Count)}\n");
        foreach (ReReviewFlag flag in baseline.Flags)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {flag.Function}: {flag.Promise}\n");
            text.Append(CultureInfo.InvariantCulture, $"      after: {flag.Stop}\n");
            text.Append(CultureInfo.InvariantCulture, $"      clear: {CommandHint.Bare("contracts", sourcePath, " --clear " + flag.Function)}{(baseline.Important.Contains(flag.Function, StringComparer.Ordinal) ? " --by <name> (two different names)" : string.Empty)}\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"A person reviews each promise, then clears the flags with {CommandHint.Quoted("contracts", sourcePath, " --clear <function>")}.");
        return ("waiting", ExitCodes.Failures, baseline.Flags, text.ToString());
    }

    internal static IReadOnlyList<SarifEntry> ToSarifEntries(SingleFileCommands.SourceInput source, Baseline baseline)
    {
        if (baseline.Flags.Count == 0 && baseline.AssistReview.Count == 0)
        {
            return [];
        }

        var sourceFile = new SourceFile(source.Path, source.Text);
        ContractSheet sheet = SheetBuilder.Build(Parser.Parse(sourceFile));
        var entries = new List<SarifEntry>(baseline.Flags.Count);
        foreach (ReReviewFlag flag in baseline.Flags)
        {
            SheetFunction? function = sheet.Functions.FirstOrDefault(f => string.Equals(f.Name, flag.Function, StringComparison.Ordinal));
            SheetPromise? promise = function?.Promises.FirstOrDefault(p => string.Equals(p.Text, flag.Promise, StringComparison.Ordinal));
            TextSpan span = promise?.Span ?? function?.NameSpan ?? new TextSpan(0, 0);
            LinePosition pos = sourceFile.GetPosition(Math.Min(span.Start, sourceFile.Text.Length));
            string message = $"{flag.Function}: {flag.Promise} (after: {flag.Stop})";
            entries.Add(new SarifEntry(DiagnosticCodes.OpenReReviewFlags.Code, Severity.Error, message, source.Path, pos.Line, pos.Column));
        }

        entries.AddRange(baseline.AssistReview.Select(item => new SarifEntry(
            DiagnosticCodes.PromiseNotApproved.Code, Severity.Error, item.Display, source.Path, 1, 1)));
        return entries;
    }

    private static string Count(int count) =>
        count == 1 ? "1 promise" : count.ToString(CultureInfo.InvariantCulture) + " promises";

    private static async Task<int> WriteSourceErrorsAsync(
        string sourcePath,
        string baselinePath,
        IReadOnlyList<ReReviewFlag> flags,
        string header,
        IReadOnlyList<Diagnostic> diagnostics,
        bool json,
        TextWriter output,
        TextWriter error,
        Baseline? baseline,
        StopImport? stops,
        bool wantsStability,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            return await WriteAsync(sourcePath, baselinePath, "errors", ExitCodes.Failures, flags, diagnostics, [], string.Empty, null, json: true, output, error, cancellationToken, baseline, stops)
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await error.WriteLineAsync(SingleFileCommands.Summary(sourcePath, diagnostics, []).AsMemory(), cancellationToken).ConfigureAwait(false);
        await error.WriteLineAsync($"The lists of .NET bindings, proof holes and trusted promises need {ShownPaths.Slashes(sourcePath)} to check without errors.".AsMemory(), cancellationToken)
            .ConfigureAwait(false);
        if (wantsStability)
        {
            await error.WriteLineAsync("Stability is checked once the file has no errors.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> WriteAsync(
        string sourcePath,
        string baselinePath,
        string status,
        int code,
        IReadOnlyList<ReReviewFlag> flags,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> problems,
        string text,
        AuditLists? lists,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Baseline? baseline = null,
        StopImport? stops = null,
        CoreProgram? program = null,
        StabilityReport? stability = null)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "audit", sourcePath, status, code, diagnostics, problems, w =>
            {
                w.WriteString("baseline", baselinePath);
                w.WriteStartObject("approvals");
                foreach (string function in baseline?.Important ?? [])
                {
                    w.WriteStartArray(function);
                    foreach (string person in baseline!.Approvals.GetValueOrDefault(function) ?? [])
                    {
                        w.WriteStringValue(person);
                    }

                    w.WriteEndArray();
                }

                w.WriteEndObject();
                baseline?.LastApproval?.Write(w);
                w.WriteStartArray("reReview");
                foreach (ReReviewFlag flag in flags)
                {
                    w.WriteStartObject();
                    FailureFeedback.WriteFields(w, flag);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                if (baseline?.AssistReview.Count > 0)
                {
                    w.WriteStartArray(AssistReviewItem.Field);
                    foreach (AssistReviewItem item in baseline.AssistReview)
                    {
                        w.WriteStartObject();
                        w.WriteString("declaration", item.Declaration);
                        w.WriteString("promise", item.Promise);
                        w.WriteString("status", AssistReviewItem.Status);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }

                if (lists is not null)
                {
                    AuditReport.WriteJson(w, lists);
                }

                if (stability is not null && program is not null)
                {
                    WriteStabilityJson(w, program, stability);
                }

                stops?.Write(w);
            }, cancellationToken).ConfigureAwait(false);
            return code;
        }

        await (problems.Count > 0 ? error : output).WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        return code;
    }
}
