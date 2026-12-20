using System.Text.Json;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.InLanguageTests;

internal static class Owner184TimeLimitTests
{
    [Test(Smoke = true)]
    private static async Task Time_limit_arguments_and_enforcement(CancellationToken cancellationToken)
    {
        (string Label, string[] Options, int? Seconds, bool CheckEmptyOutput)[] rows =
        [
            ("zero seconds", ["--time-limit", "0s"], null, true),
            ("letters without a number", ["--time-limit", "abc"], null, true),
            ("missing unit", ["--time-limit", "10"], null, true),
            ("negative seconds", ["--time-limit", "-5s"], null, true),
            ("zero minutes", ["--time-limit", "0m"], null, true),
            ("too many minutes", ["--time-limit", "1441m"], null, true),
            ("too many seconds", ["--time-limit", "86401s"], null, true),
            ("fractional seconds", ["--time-limit", "1.5s"], null, true),
            ("seconds without a number", ["--time-limit", "s"], null, true),
            ("too many hours with empty standard output", ["--time-limit", "25h"], null, true),
            ("unsupported days", ["--time-limit", "1d"], null, true),
            ("mixed units with empty standard output", ["--time-limit", "1h30m"], null, true),
            ("missing flag value", ["--time-limit"], null, false),
            ("explicit seconds", ["--time-limit", "30s"], 30, false),
            ("explicit minutes", ["--time-limit", "5m"], 300, false),
            ("maximum minutes", ["--time-limit", "1440m"], 86_400, false),
            ("default", [], 600, false),
            ("one hour", ["--time-limit", "1h"], 3_600, false),
            ("maximum hours", ["--time-limit", "24h"], 86_400, false),
            ("hours beyond maximum", ["--time-limit", "25h"], null, false),
            ("zero hours", ["--time-limit", "0h"], null, false),
            ("fractional hours", ["--time-limit", "1.5h"], null, false),
            ("mixed hours and minutes", ["--time-limit", "1h30m"], null, false),
            ("hours without a number", ["--time-limit", "h"], null, false),
            ("negative hours", ["--time-limit", "-1h"], null, false),
            ("uppercase hours", ["--time-limit", "1H"], null, false),
        ];
        using TestKit kit = TestKit.Open("time-limit-options");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        await FunctionRows.RunAsync(rows, static row => row.Label, async (row, token) =>
        {
            if (row.Seconds is int seconds)
            {
                await AssertLimitAsync(kit, seconds, token, row.Options).ConfigureAwait(false);
                return;
            }

            string[] arguments = ["test", "test-library.agni", .. row.Options];
            ProcessResult result = await kit.AgniAsync(token, arguments).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, "exit code");
            if (row.Options.Length == 1)
            {
                Check.Contains("--time-limit needs a value", result.Error);
                return;
            }

            Check.Contains("--time-limit needs a whole number followed by s for seconds, m for minutes or h for hours, as in 30s, 5m or 1h", result.Error);
            Check.Contains($"but '{row.Options[1]}' was given", result.Error);
            if (row.CheckEmptyOutput)
            {
                Check.Equal(string.Empty, result.Output, "standard output");
            }
        }, cancellationToken).ConfigureAwait(false);

        await FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Timeout in text", AgniTestCommandTests.The_time_limit_stops_a_test_that_never_ends_names_it_and_fails),
                ("Timeout in JSON", AgniTestCommandTests.The_time_limit_in_json),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task Time_limit_help_and_filter_order(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Flag order and help", D179_the_flag_works_before_the_filter_and_is_in_the_help),
                ("Hours in help", Owner198TimeLimitHoursTests.D198_the_help_mentions_hours),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task D179_the_flag_works_before_the_filter_and_is_in_the_help(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("time-limit-order");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--time-limit", "30s", "squares two").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Contains("1 passed", result.Output);
        ProcessResult help = await kit.AgniAsync(cancellationToken, "test", "--help").ConfigureAwait(false);
        Check.Contains("--time-limit <30s, 5m or 1h>", help.Output);
        Check.Contains("'--time-limit 30s'", help.Output);
        Check.Contains("10 minutes", help.Output);
        ProcessResult all = await kit.AgniAsync(cancellationToken, "--help").ConfigureAwait(false);
        Check.Equal(0, all.ExitCode, "exit code");
    }

    private static async Task AssertLimitAsync(TestKit kit, int seconds, CancellationToken cancellationToken, params string[] extra)
    {
        string[] arguments = ["test", "test-library.agni", "--json", .. extra];
        ProcessResult result = await kit.AgniAsync(cancellationToken, arguments).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal(seconds, doc.RootElement.GetProperty("timeLimitSeconds").GetInt32(), "timeLimitSeconds");
    }
}
