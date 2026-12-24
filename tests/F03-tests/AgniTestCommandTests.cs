using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.InLanguageTests;

internal static class AgniTestCommandTests
{
    [Test(Smoke = true)]
    private static Task Test_run_outcomes_and_reports(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Passing report", All_passing_tests_are_reported_and_give_0),
                ("Failed assert and continued execution", A_failed_assert_gives_the_exact_stop_message_and_the_others_still_run),
                ("Safety stop", A_safety_check_stop_fails_only_that_test),
                ("Mixed JSON outcomes", Json_reports_each_test_with_its_outcome_output_and_message),
                ("Passing JSON outcomes", Json_of_an_all_passing_run),
                ("Tests of used files, each once, grouped by file", static async cancellationToken =>
                {
                    using TestKit kit = TestKit.Open("used-files");
                    string intent = new string('/', 2) + " Gives the number unchanged.\n";
                    await File.WriteAllTextAsync(Path.Combine(kit.Folder, "units.agni"),
                        intent + "pub fn one(n: Int) -> Int {\n    return n\n}\n\ntest \"units keep the number\" {\n    assert one(3) == 3\n}\n", cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(kit.Folder, "prices.agni"),
                        "use units\n\n" + intent + "pub fn same(n: Int) -> Int {\n    return units.one(n)\n}\n\ntest \"prices keep the number\" {\n    assert same(4) == 4\n}\n", cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(kit.Folder, "app.agni"),
                        "use prices\nuse units\n\nfn main() {\n    print(\"{prices.same(units.one(1))}\")\n}\n\ntest \"app runs\" {\n    assert prices.same(2) == 2\n}\n", cancellationToken).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "app.agni").ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, "exit code: " + result.Output + result.Error);
                    Check.Equal(
                        "Tests in app.agni:\nPASS  app runs  (# ms)\n"
                        + "Tests in prices.agni:\nPASS  prices keep the number  (# ms)\n"
                        + "Tests in units.agni:\nPASS  units keep the number  (# ms)\n"
                        + "Result: 3 passed, 0 failed, 3 total in # s\n",
                        TestKit.WithoutTimes(result.Output),
                        "report");
                }),
                ("Stop paths start at the project folder", static async cancellationToken =>
                {
                    using TestKit kit = TestKit.Open("project-paths");
                    string folder = Path.Combine(kit.Folder, "shop", "parts");
                    Directory.CreateDirectory(folder);
                    await File.WriteAllTextAsync(Path.Combine(kit.Folder, "shop", "agni.toml"), "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(folder, "second.agni"),
                        new string('/', 2) + " Gives the second item.\npub fn second(xs: List<Int>) -> Int {\n    return xs[1]\n}\n", cancellationToken).ConfigureAwait(false);
                    string path = Path.Combine(folder, "app.agni");
                    await File.WriteAllTextAsync(path,
                        "use second\n\nfn main() {\n    print(\"{second.second([1])}\")\n}\n\ntest \"other file\" {\n    assert second.second([1]) == 1\n}\n\ntest \"this file\" {\n    assert 1 == 2\n}\n", cancellationToken).ConfigureAwait(false);
                    foreach (string typed in new[] { path, Path.Combine("shop", "parts", "app.agni") })
                    {
                        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", typed).ConfigureAwait(false);
                        Check.Contains(" at parts/second.agni:3:", run.Error);
                        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", typed).ConfigureAwait(false);
                        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
                        Check.Contains(" at parts/second.agni:3:", result.Output);
                        Check.Contains(" at parts/app.agni:12:5\n", result.Output);
                    }
                }),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task All_passing_tests_are_reported_and_give_0(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("all-pass");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(
            "PASS  squares two  (# ms)\nPASS  squares minus three  (# ms)\nResult: 2 passed, 0 failed, 2 total in # s\n",
            TestKit.WithoutTimes(result.Output),
            "report");
        Check.Equal(string.Empty, result.Error, "standard error");
    }

    private static async Task A_failed_assert_gives_the_exact_stop_message_and_the_others_still_run(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("one-fails");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(
            "PASS  doubles two  (# ms)\n"
            + "FAIL  doubles three wrongly  (# ms)\n"
            + "      checking three\n"
            + "      Agni stopped the program: assert failed in double(3) == 7 at test-math.agni:18:5\n"
            + "PASS  doubles zero  (# ms)\n"
            + "Result: 2 passed, 1 failed, 3 total in # s\n",
            TestKit.WithoutTimes(result.Output),
            "report");
    }

    private static async Task A_safety_check_stop_fails_only_that_test(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("overflow");
        await kit.CopySampleAsync("test-overflow.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-overflow.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(
            "FAIL  grows too far  (# ms)\n"
            + "      Agni stopped the program: whole-number overflow in 1000000000000 * 1000000000 at test-overflow.agni:4:14\n"
            + "PASS  grows a little  (# ms)\n"
            + "Result: 1 passed, 1 failed, 2 total in # s\n",
            TestKit.WithoutTimes(result.Output),
            "report");
    }

    [Test]
    private static async Task Main_is_not_run_and_passing_output_is_not_shown(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("no-main");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult math = await kit.AgniAsync(cancellationToken, "test", "test-math.agni").ConfigureAwait(false);
        Check.DoesNotContain("main ran", math.Output + math.Error);
        ProcessResult library = await kit.AgniAsync(cancellationToken, "test", "test-library.agni").ConfigureAwait(false);
        Check.DoesNotContain("minus three", library.Output.Replace("squares minus three", string.Empty, StringComparison.Ordinal));
    }

    [Test(Smoke = true)]
    private static Task Test_name_filters(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Substring match", The_filter_runs_only_tests_whose_name_contains_it),
                ("Exact text with spaces", The_filter_is_exact_text_and_may_hold_spaces),
                ("No match text", A_filter_that_matches_nothing_fails_and_names_the_filter),
                ("No match JSON", A_filter_that_matches_nothing_in_json),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task The_filter_runs_only_tests_whose_name_contains_it(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("filter");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "two").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Output + result.Error);
        Check.Equal(
            "PASS  doubles two  (# ms)\nResult: 1 passed, 0 failed, 1 total in # s; 2 left out because the name does not contain 'two'\n",
            TestKit.WithoutTimes(result.Output),
            "report");
    }

    private static async Task The_filter_is_exact_text_and_may_hold_spaces(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("filter-spaces");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "doubles z").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("PASS  doubles zero", result.Output);
        Check.Contains("1 total", result.Output);
        ProcessResult upper = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "Doubles").ConfigureAwait(false);
        Check.Equal(1, upper.ExitCode, "a filter with other capital letters matches nothing");
    }

    private static async Task A_filter_that_matches_nothing_fails_and_names_the_filter(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("no-match");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "tripel").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Equal(
            "No test name in test-math.agni contains 'tripel', so nothing ran. Its tests are: \"doubles two\", \"doubles three wrongly\", \"doubles zero\".\n",
            result.Error,
            "standard error");
    }

    private static async Task A_filter_that_matches_nothing_in_json(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("no-match-json");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "tripel", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("no-match", root.GetProperty("status").GetString(), "status");
        Check.Equal(false, root.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal("tripel", root.GetProperty("filter").GetString(), "filter");
        Check.Equal(0, root.GetProperty("total").GetInt32(), "total");
        Check.Equal(3, root.GetProperty("filteredOut").GetInt32(), "filteredOut");
        Check.Contains("'tripel'", root.GetProperty("message").GetString()!);
    }

    [Test(Smoke = true)]
    private static Task Tests_missing_or_not_built(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("No tests text", A_file_with_no_tests_succeeds_with_a_clear_message),
                ("No tests JSON", A_file_with_no_tests_in_json),
                ("Source mistakes text", A_file_with_mistakes_runs_nothing_and_gives_1),
                ("Source mistakes JSON", A_file_with_mistakes_in_json_says_not_built),
                ("Missing operand and folder operand", No_file_is_not_available_and_a_folder_is_a_usage_error),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task A_file_with_no_tests_succeeds_with_a_clear_message(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("no-tests");
        await kit.CopySampleAsync("test-none.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-none.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Equal("test-none.agni has no tests, so nothing ran. Write one as 'test \"name\" { assert ... }'.\n", result.Output, "standard output");
        Check.Equal(string.Empty, result.Error, "standard error");
    }

    private static async Task A_file_with_no_tests_in_json(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("no-tests-json");
        await kit.CopySampleAsync("test-none.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-none.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("no-tests", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(true, doc.RootElement.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal(0, doc.RootElement.GetProperty("tests").GetArrayLength(), "tests");
    }

    private static async Task A_file_with_mistakes_runs_nothing_and_gives_1(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("mistake");
        await kit.CopySampleAsync("test-mistake.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-mistake.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Contains("error AGNI2005", result.Error);
        Check.Contains("test-mistake.agni: 1 error. No tests ran.", result.Error);
    }

    private static async Task A_file_with_mistakes_in_json_says_not_built(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("mistake-json");
        await kit.CopySampleAsync("test-mistake.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-mistake.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("test", root.GetProperty("command").GetString(), "command");
        Check.Equal("not-built", root.GetProperty("status").GetString(), "status");
        Check.Equal("AGNI2005", root.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "code");
    }

    private static async Task Json_reports_each_test_with_its_outcome_output_and_message(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("json");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("test", root.GetProperty("command").GetString(), "command");
        Check.Equal("failed", root.GetProperty("status").GetString(), "status");
        Check.Equal(false, root.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal(1, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.Equal(JsonValueKind.Null, root.GetProperty("filter").ValueKind, "filter");
        Check.Equal(2, root.GetProperty("passed").GetInt32(), "passed");
        Check.Equal(1, root.GetProperty("failed").GetInt32(), "failed");
        Check.Equal(3, root.GetProperty("total").GetInt32(), "total");
        Check.Equal(600, root.GetProperty("timeLimitSeconds").GetInt32(), "timeLimitSeconds");
        JsonElement[] tests = [.. root.GetProperty("tests").EnumerateArray()];
        Check.SameItems(["doubles two", "doubles three wrongly", "doubles zero"], tests.Select(t => t.GetProperty("name").GetString()!), "names");
        Check.SameItems(["passed", "failed", "passed"], tests.Select(t => t.GetProperty("outcome").GetString()!), "outcomes");
        Check.Equal("checking three\n", tests[1].GetProperty("output").GetString(), "output");
        Check.Equal(
            "Agni stopped the program: assert failed in double(3) == 7 at test-math.agni:18:5",
            tests[1].GetProperty("message").GetString(),
            "message");
        Check.True(!tests[0].TryGetProperty("message", out _), "a passed test has no message");
    }

    private static async Task Json_of_an_all_passing_run(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("json-pass");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--json", "squares").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("passed", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(true, doc.RootElement.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal("squares", doc.RootElement.GetProperty("filter").GetString(), "filter");
        Check.Equal("minus three\n", doc.RootElement.GetProperty("tests")[1].GetProperty("output").GetString(), "printed output is kept in JSON");
    }

    internal static async Task The_time_limit_stops_a_test_that_never_ends_names_it_and_fails(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("time-limit");
        await kit.CopySampleAsync("test-forever.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-forever.agni", "--time-limit", "3s").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(
            "PASS  quick one  (# ms)\n"
            + "FAIL  never ends  (# ms)\n"
            + "      The time limit of 3 seconds for the whole run ran out while this test was running, so it was stopped and no further tests ran.\n"
            + "Result: 1 passed, 1 failed, 2 total in # s; 1 not run because the time limit ran out\n",
            TestKit.WithoutTimes(result.Output),
            "report");
    }

    internal static async Task The_time_limit_in_json(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("time-limit-json");
        await kit.CopySampleAsync("test-forever.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-forever.agni", "--json", "--time-limit", "2s").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("timed-out", root.GetProperty("status").GetString(), "status");
        Check.Equal(2, root.GetProperty("timeLimitSeconds").GetInt32(), "timeLimitSeconds");
        Check.Equal(1, root.GetProperty("notRun").GetInt32(), "notRun");
        Check.Equal("timed-out", root.GetProperty("tests")[1].GetProperty("outcome").GetString(), "outcome");
        Check.Equal("never ends", root.GetProperty("tests")[1].GetProperty("name").GetString(), "name");
    }

    [Test]
    private static async Task Ctrl_c_stops_the_tests_with_130(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("ctrl-c");
        string source = await kit.CopySampleAsync("test-forever.agni", cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
        {
            using var stopSoon = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopSoon.CancelAfter(TimeSpan.FromSeconds(5));
            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = await AgniCommandLine.RunAsync(["test", source], output, error, stopSoon.Token).ConfigureAwait(false);
            Check.Equal(130, code, "exit code");
            Check.Contains("Cancelled.", error.ToString());
            return;
        }

        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            WorkingDirectory = kit.Folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(TestKit.AgniProgram);
        start.ArgumentList.Add("test");
        start.ArgumentList.Add("test-forever.agni");
        using var process = new Process { StartInfo = start };
        process.Start();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            string? first = await process.StandardOutput.ReadLineAsync(limit.Token).ConfigureAwait(false);
            Check.True(first is not null && first.StartsWith("PASS  quick one", StringComparison.Ordinal), "first line: " + first);
            await Task.Delay(TimeSpan.FromMilliseconds(500), limit.Token).ConfigureAwait(false);
            ProcessResult signal = await ProcessRun
                .RunAsync("kill", ["-INT", process.Id.ToString(CultureInfo.InvariantCulture)], kit.Folder, environment: null, limit.Token)
                .ConfigureAwait(false);
            Check.Equal(0, signal.ExitCode, "kill exit code");
            Task<string> error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            Check.Equal(130, process.ExitCode, "exit code");
            Check.Contains("Cancelled.", await error.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Test]
    private static async Task More_than_one_word_after_the_file_is_a_usage_error(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("two-words");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "two", "zero").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Equal(
            "'agni test' takes one .agni file and at most one name filter, but 'two' 'zero' came after 'test-math.agni'.\n",
            result.Error,
            "standard error");
    }

    [Test]
    private static async Task A_missing_file_or_a_file_that_is_not_agni_is_a_usage_error(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("bad-file");
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "test", "absent.agni").ConfigureAwait(false);
        Check.Equal(2, missing.ExitCode, "missing exit code");
        Check.Contains("The file 'absent.agni' was not found.", missing.Error);
        ProcessResult other = await kit.AgniAsync(cancellationToken, "test", "notes.txt").ConfigureAwait(false);
        Check.Equal(2, other.ExitCode, "not agni exit code");
        Check.Contains("is not an Agni file", other.Error);
    }

    private static async Task No_file_is_not_available_and_a_folder_is_a_usage_error(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("not-available");
        ProcessResult none = await kit.AgniAsync(cancellationToken, "test", "--json").ConfigureAwait(false);
        Check.Equal(3, none.ExitCode, "no file exit code");
        using (JsonDocument doc = JsonDocument.Parse(none.Output))
        {
            Check.Equal("not-available", doc.RootElement.GetProperty("status").GetString(), "status");
        }

        ProcessResult folder = await kit.AgniAsync(cancellationToken, "test", ".").ConfigureAwait(false);
        Check.Equal(2, folder.ExitCode, "folder exit code");
        Check.Contains("'.' is a folder, not a file. 'agni test' takes one .agni file.", folder.Error);
    }

    [Test]
    private static async Task Project_options_with_a_file_are_not_available_yet(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("options");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni", "--changed", "--json").ConfigureAwait(false);
        Check.Equal(3, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("not-available", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Contains("--changed", doc.RootElement.GetProperty("message").GetString()!);
    }

    [Test]
    private static async Task Testing_leaves_no_files_beside_the_source(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("clean");
        await kit.CopySampleAsync("test-math.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-math.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.SameItems(["test-math.agni"], kit.FileNames(), "files beside the source");
    }

    [Test]
    private static async Task Help_describes_the_single_file_form(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("help");
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "--help").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Usage: agni test <file.agni> [name filter] [options]", result.Output);
        Check.Contains("Status: works on one .agni file", result.Output);
        Check.Contains("10 minutes", result.Output);
    }
}
