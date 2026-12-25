namespace Agni.Web.Tests.FilesCalls;

internal sealed class MovableClock : TimeProvider
{
    internal TimeSpan Moved { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Moved;
}
