using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.InLanguageTests;

internal static class Owner198TimeLimitHoursTests
{
    [Test(Smoke = true)]
    private static async Task D198_hours_are_accepted_up_to_twenty_four(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("owner198-hours");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        await AssertLimitAsync(kit, 3_600, "1h", cancellationToken).ConfigureAwait(false);
        await AssertLimitAsync(kit, 86_400, "24h", cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task D198_more_than_twenty_four_hours_and_mixed_or_fractional_forms_are_refused(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("owner198-hours-bad");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        foreach (string bad in new[] { "25h", "0h", "1.5h", "1h30m", "h", "-1h", "1H" })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--time-limit", bad).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, "exit code for " + bad);
            Check.Contains("--time-limit needs a whole number followed by s for seconds, m for minutes or h for hours, as in 30s, 5m or 1h", result.Error);
            Check.Contains($"but '{bad}' was given", result.Error);
        }
    }

    [Test]
    private static async Task D198_the_help_mentions_hours(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("owner198-hours-help");
        ProcessResult help = await kit.AgniAsync(cancellationToken, "test", "--help").ConfigureAwait(false);
        Check.Contains("--time-limit <30s, 5m or 1h>", help.Output);
        Check.Contains("'--time-limit 1h'", help.Output);
    }

    private static async Task AssertLimitAsync(TestKit kit, int seconds, string value, CancellationToken cancellationToken)
    {
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "test-library.agni", "--json", "--time-limit", value).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal(seconds, doc.RootElement.GetProperty("timeLimitSeconds").GetInt32(), "timeLimitSeconds for " + value);
    }
}
