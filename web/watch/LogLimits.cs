namespace AgniWatch;

public sealed record LogLimits(int Days, long Bytes)
{
    private const long LargestPart = 100L * 1024 * 1024;

    public static LogLimits Usual { get; } = new(90, 10_000L * 1024 * 1024);

    public long PartBytes => Math.Min(LargestPart, Bytes / 10);
}
