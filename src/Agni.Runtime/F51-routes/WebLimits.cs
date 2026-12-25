namespace Agni.Runtime;

public sealed record WebLimits(long BodyBytes, long Seconds, long Rows, long PerMinute)
{
    public static WebLimits Default { get; } = new(1_048_576, 30, 50, 300);

    public static WebLimits Most { get; } = new(104_857_600, 300, 1000, 6000);
}
