using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.AuditExplain;

internal static class StopReportTests
{
    private const string Report = "stops.jsonl";

    private const string ReportVariable = "AGNI_STOP_REPORT";

    [Test]
    private static async Task A_stop_report_file_is_written_by_a_compiled_program_and_turned_into_flags_by_audit(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] rows =
        [
            ("written only when named", A_compiled_program_appends_one_line_per_stop_only_when_the_variable_names_a_file),
            ("audit flags matching stops", Audit_with_stops_flags_the_promises_of_this_program_once),
            ("usage and test runs", A_missing_report_is_a_usage_error_and_test_runs_write_nothing),
        ];
        foreach (var (label, check) in rows)
        {
            await TestRows.RunAsync(label, check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<ProcessResult> RunBuiltAsync(CliKit kit, string? report, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { [ReportVariable] = report };
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Path.Combine(kit.Folder, "bin", "feedback-bank.dll")], kit.Folder, environment, cancellationToken)
            .ConfigureAwait(false);
        return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
    }

    private static async Task<string[]> ReportLinesAsync(CliKit kit, CancellationToken cancellationToken)
    {
        string path = Path.Combine(kit.Folder, Report);
        return File.Exists(path)
            ? (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : [];
    }

    private static async Task A_compiled_program_appends_one_line_per_stop_only_when_the_variable_names_a_file(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-stop-report-written");
        await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", Bank, "--msbuild").ConfigureAwait(false);
        Check.Equal(0, build.ExitCode, "built: " + build.Error);

        ProcessResult quiet = await RunBuiltAsync(kit, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, quiet.ExitCode, "stopped without the variable");
        ProcessResult blank = await RunBuiltAsync(kit, string.Empty, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, blank.ExitCode, "stopped with an empty variable");
        Check.Equal(0, (await ReportLinesAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "nothing is written unless the variable names a file");

        ProcessResult first = await RunBuiltAsync(kit, Report, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, first.ExitCode, "stopped");
        Check.Equal(EnsuresStop + "\n", first.Error, "standard error is unchanged");
        await RunBuiltAsync(kit, Path.Combine(kit.Folder, Report), cancellationToken).ConfigureAwait(false);
        string[] lines = await ReportLinesAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.Equal(2, lines.Length, "one line per stop, appended");
        foreach (string line in lines)
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            Check.Equal("feedback-bank", root.GetProperty("program").GetString(), "program");
            Check.Equal(EnsuresStop, root.GetProperty("stop").GetString(), "stop message");
            string time = root.GetProperty("time").GetString() ?? string.Empty;
            Check.True(DateTimeOffset.TryParse(time, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _) && time.EndsWith('Z'), "time in UTC: " + time);
            Check.Equal(3, root.EnumerateObject().Count(), "time, program and stop only");
        }

        ProcessResult blocked = await RunBuiltAsync(kit, kit.Folder, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, blocked.ExitCode, "a report that cannot be written does not change the exit code");
        Check.Contains(EnsuresStop + "\nAgni could not add this stop to the stop report ", blocked.Error);
    }

    private static async Task Audit_with_stops_flags_the_promises_of_this_program_once(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f33-stop-report-audit", cancellationToken).ConfigureAwait(false);
        string other = EnsuresStop.Replace("feedback-bank.agni", "other.agni", StringComparison.Ordinal);
        await kit.WriteAsync(Report, string.Join("\n",
            "{\"time\":\"2026-12-20T10:00:00.000Z\",\"program\":\"other\",\"stop\":\"" + other + "\"}",
            "not a stop line",
            "{\"time\":\"2026-12-20T10:00:01.000Z\",\"program\":\"feedback-bank\",\"stop\":\"" + EnsuresStop + "\"}",
            "{\"time\":\"2026-12-20T10:00:02.000Z\",\"program\":\"feedback-bank\",\"stop\":\"" + EnsuresStop + "\"}",
            "{\"time\":\"2026-12-20T10:00:03.000Z\",\"program\":\"feedback-bank\",\"stop\":\"Agni stopped the program: assert failed at feedback-bank.agni:3:1\"}") + "\n",
            cancellationToken).ConfigureAwait(false);
        string reportBefore = await File.ReadAllTextAsync(Path.Combine(kit.Folder, Report), cancellationToken).ConfigureAwait(false);

        ProcessResult plain = await kit.AgniAsync(cancellationToken, "audit", Bank).ConfigureAwait(false);
        Check.Equal(0, plain.ExitCode, "without --stops the report is not read");

        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Bank, "--stops", Report).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, "a promise now waits: " + audit.Error);
        Check.Contains("Read 5 lines of the stop report stops.jsonl: 3 stops of feedback-bank, 1 line not a stop-report line and left out; 1 promise newly flagged for re-review.\n", audit.Output);
        Check.Contains("  withdraw: ensures result >= 0\n      after: " + EnsuresStop + "\n", audit.Output);
        JsonElement[] flags = await FlagsAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, flags.Length, "one flag per promise");
        Check.Equal(EnsuresStop, flags[0].GetProperty("stop").GetString(), "the stop message is kept as 'agni run' keeps it");

        ProcessResult again = await kit.AgniAsync(cancellationToken, "audit", Bank, "--stops", Report, "--json").ConfigureAwait(false);
        Check.Equal(1, again.ExitCode, "still waiting");
        using JsonDocument doc = JsonDocument.Parse(again.Output);
        JsonElement stops = doc.RootElement.GetProperty("stopReport");
        Check.Equal("feedback-bank", stops.GetProperty("program").GetString(), "program");
        Check.Equal(5, stops.GetProperty("lines").GetInt32(), "lines");
        Check.Equal(3, stops.GetProperty("matching").GetInt32(), "matching");
        Check.Equal(1, stops.GetProperty("unreadable").GetInt32(), "unreadable");
        Check.Equal(0, stops.GetProperty("newFlags").GetArrayLength(), "reading the same report again flags nothing new");
        Check.Equal(1, doc.RootElement.GetProperty("reReview").GetArrayLength(), "the waiting flag is listed");
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "still one flag");
        Check.Equal(reportBefore, await File.ReadAllTextAsync(Path.Combine(kit.Folder, Report), cancellationToken).ConfigureAwait(false), "the stop report is never changed");
    }

    private static async Task A_missing_report_is_a_usage_error_and_test_runs_write_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-stop-report-usage");
        string text = await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "audit", Bank, "--stops", "absent.jsonl").ConfigureAwait(false);
        Check.Equal(2, missing.ExitCode, "usage error");
        Check.Contains("The stop report 'absent.jsonl' was not found.", missing.Error);
        ProcessResult novalue = await kit.AgniAsync(cancellationToken, "audit", Bank, "--stops").ConfigureAwait(false);
        Check.Equal(2, novalue.ExitCode, "--stops needs a file");

        await kit.WriteAsync(Bank, text + "\ntest \"withdraw too much\" {\n    print(\"{withdraw(5, 9)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { [ReportVariable] = Path.Combine(kit.Folder, Report) };
        ProcessResult test = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Agni.Tests.Tooling.Agni.Program, "test", Bank], kit.Folder, environment, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(1, test.ExitCode, "the test fails: " + test.Output + test.Error);
        Check.Equal(0, (await ReportLinesAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "a stop inside agni test is not a program stop");
    }
}
