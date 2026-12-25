namespace Agni.Web.Tests.Access;

internal sealed class LoginClock : TimeProvider
{
    private long _ticks = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000).Ticks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    internal void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
}
