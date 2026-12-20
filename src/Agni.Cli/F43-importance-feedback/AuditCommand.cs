using System.Globalization;
using System.Text;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class AuditCommand
{
    public const string Detail =
        "Lists the promises waiting for re-review: when a broken promise stopped a program run with 'agni run', the promise is flagged in "
        + "name.baseline.json, and the flag stays until a person clears it with 'agni contracts name.agni --clear <function>'. It gives 0 when "
        + "nothing waits and 1 when a promise waits or the baseline cannot be used. Never clear a flag yourself: only a person does, with --clear. "
        + "With --stops <file> it first reads the stop report a compiled program wrote while the environment variable AGNI_STOP_REPORT named that file, "
        + "and flags each promise whose stop came from this program, exactly as 'agni run' does; the stop report itself is never changed.";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        string sourcePath = source.Path;
        bool json = input.Json;
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        string? stopsPath = input.Options.GetValueOrDefault(StopReportImport.Option);
        StopImport? stops = null;
        if (stopsPath is not null)
        {
            string? problem = StopReportImport.UsageProblem(stopsPath);
            if (problem is null)
            {
                (stops, problem) = await StopReportImport.ImportAsync(sourcePath, stopsPath, cancellationToken).ConfigureAwait(false);
            }

            if (problem is not null || stops is null)
            {
                return await AgniCommandLine.ReportUsageAsync([problem ?? $"The stop report '{stopsPath}' could not be read."], json, output, error, cancellationToken).ConfigureAwait(false);
            }

            if (!json)
            {
                await output.WriteLineAsync(stops.Summary().AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        string path = Baseline.PathFor(sourcePath);
        string name = Path.GetFileName(path);
        if (!File.Exists(path))
        {
            if (reportPath is not null
                && await SingleFileCommands.TryWriteReportAsync(reportPath, [], json, output, error, cancellationToken).ConfigureAwait(false) is int failedNoBaseline)
            {
                return failedNoBaseline;
            }

            string message = $"{sourcePath} has no baseline ({name}), so nothing is approved yet and no promise waits for re-review.";
            return await WriteAsync(sourcePath, path, "no-baseline", ExitCodes.Success, [], [], message, json, output, error, cancellationToken, stops: stops).ConfigureAwait(false);
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        if (baseline is null)
        {
            string problem = $"The baseline {name} cannot be used: {string.Join("; ", problems)}. Ask a person to restore it from the last reviewed commit.";
            if (reportPath is not null)
            {
                SarifEntry brokenEntry = new(DiagnosticCodes.BaselineUnreadable.Code, Severity.Error, problem, sourcePath, 1, 1);
                if (await SingleFileCommands.TryWriteReportAsync(reportPath, [brokenEntry], json, output, error, cancellationToken).ConfigureAwait(false) is int failedBroken)
                {
                    return failedBroken;
                }
            }

            return await WriteAsync(sourcePath, path, "errors", ExitCodes.Failures, [], [problem], problem, json, output, error, cancellationToken, stops: stops).ConfigureAwait(false);
        }

        if (reportPath is not null)
        {
            IReadOnlyList<SarifEntry> entries = await DeepWork.RunAsync(() => ToSarifEntries(source, baseline), cancellationToken).ConfigureAwait(false);
            if (await SingleFileCommands.TryWriteReportAsync(reportPath, entries, json, output, error, cancellationToken).ConfigureAwait(false) is int failedReport)
            {
                return failedReport;
            }
        }

        string namesText = string.Join("\n", baseline.Important.Select(f => f + ": " + (baseline.Approvals.TryGetValue(f, out var names) ? string.Join(", ", names) : "no names")));
        if (baseline.Flags.Count == 0)
        {
            string message = $"No promise of {sourcePath} waits for re-review." + (namesText.Length == 0 ? string.Empty : "\n" + namesText);
            return await WriteAsync(sourcePath, path, "clear", ExitCodes.Success, [], [], message, json, output, error, cancellationToken, baseline, stops).ConfigureAwait(false);
        }

        var text = new StringBuilder(namesText.Length == 0 ? string.Empty : namesText + "\n");
        text.Append(CultureInfo.InvariantCulture, $"Waiting for re-review in {name}: {Count(baseline.Flags.Count)}\n");
        foreach (ReReviewFlag flag in baseline.Flags)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {flag.Function}: {flag.Promise}\n");
            text.Append(CultureInfo.InvariantCulture, $"      after: {flag.Stop}\n");
            text.Append(CultureInfo.InvariantCulture, $"      clear: agni contracts {sourcePath} --clear {flag.Function}{(baseline.Important.Contains(flag.Function, StringComparer.Ordinal) ? " --by <name> (two different names)" : string.Empty)}\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"A person reviews each promise, then clears the flags with 'agni contracts {sourcePath} --clear <function>'.");
        return await WriteAsync(sourcePath, path, "waiting", ExitCodes.Failures, baseline.Flags, [], text.ToString(), json, output, error, cancellationToken, baseline, stops)
            .ConfigureAwait(false);
    }

    internal static IReadOnlyList<SarifEntry> ToSarifEntries(SingleFileCommands.SourceInput source, Baseline baseline)
    {
        if (baseline.Flags.Count == 0)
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

        return entries;
    }

    private static string Count(int count) =>
        count == 1 ? "1 promise" : count.ToString(CultureInfo.InvariantCulture) + " promises";

    private static async Task<int> WriteAsync(
        string sourcePath,
        string baselinePath,
        string status,
        int code,
        IReadOnlyList<ReReviewFlag> flags,
        IReadOnlyList<string> problems,
        string text,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Baseline? baseline = null,
        StopImport? stops = null)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "audit", sourcePath, status, code, [], problems, w =>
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
                w.WriteStartArray("reReview");
                foreach (ReReviewFlag flag in flags)
                {
                    w.WriteStartObject();
                    FailureFeedback.WriteFields(w, flag);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                stops?.Write(w);
            }, cancellationToken).ConfigureAwait(false);
            return code;
        }

        await (problems.Count > 0 ? error : output).WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        return code;
    }
}
