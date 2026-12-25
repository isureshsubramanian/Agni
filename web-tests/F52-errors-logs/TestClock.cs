namespace Agni.Web.Tests.ErrorsLogs;

internal sealed class TestClock : TimeProvider
{
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref ticks);

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
}
