namespace AgniWatch;

internal static class ComputerClock
{
    public static readonly TimeSpan Slack = TimeSpan.FromSeconds(10);

    public static bool IsAhead(DateTimeOffset at, DateTimeOffset now) => at - now > Slack;

    public static DateTimeOffset NotAfter(DateTimeOffset at, DateTimeOffset now) => at < now ? at : now;
}
