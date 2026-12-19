using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.InLanguageTests;

internal static class Owner184TimeLimitTests
{
    [Test(Smoke = true)]
    private static async Task D179_a_bad_time_limit_is_a_usage_error_that_names_the_accepted_form(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("bad-time-limit");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        foreach (string bad in new[] { "0s", "abc", "10", "-5s", "0m", "1441m", "86401s", "1.5s", "s", "25h", "1d", "1h30m" })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--time-limit", bad).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, "exit code for " + bad);
            Check.Contains("--time-limit needs a whole number followed by s for seconds, m for minutes or h for hours, as in 30s, 5m or 1h", result.Error);
            Check.Contains($"but '{bad}' was given", result.Error);
            Check.Equal(string.Empty, result.Output, "standard output for " + bad);
        }
    }

    [Test]
    private static async Task D179_a_missing_time_limit_value_is_a_usage_error(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("missing-time-limit");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--time-limit").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, "exit code");
        Check.Contains("--time-limit needs a value", result.Error);
    }

    [Test(Smoke = true)]
    private static async Task D179_the_time_limit_is_reported_in_json_in_seconds_and_defaults_to_ten_minutes(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("time-limit-values");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        await AssertLimitAsync(kit, 30, cancellationToken, "--time-limit", "30s").ConfigureAwait(false);
        await AssertLimitAsync(kit, 300, cancellationToken, "--time-limit", "5m").ConfigureAwait(false);
        await AssertLimitAsync(kit, 86_400, cancellationToken, "--time-limit", "24h".Replace("24h", "1440m", StringComparison.Ordinal)).ConfigureAwait(false);
        await AssertLimitAsync(kit, 600, cancellationToken).ConfigureAwait(false);
    }

    [Test]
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
