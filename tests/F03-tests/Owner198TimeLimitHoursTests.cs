using Agni.TestRunner;


namespace Agni.Tests.InLanguageTests;

internal static class Owner198TimeLimitHoursTests
{
    internal static async Task D198_the_help_mentions_hours(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("owner198-hours-help");
        ProcessResult help = await kit.AgniAsync(cancellationToken, "test", "--help").ConfigureAwait(false);
        Check.Contains("--time-limit <30s, 5m or 1h>", help.Output);
        Check.Contains("'--time-limit 1h'", help.Output);
    }
}
