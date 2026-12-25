using System.Threading.Channels;

namespace Agni.Web.Tests.FilesCalls;

internal sealed class ManualCallClock : TimeProvider
{
    private readonly Channel<ManualCallTimer> timers = Channel.CreateUnbounded<ManualCallTimer>();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualCallTimer(callback, state, dueTime);
        timers.Writer.TryWrite(timer);
        return timer;
    }

    internal ValueTask<ManualCallTimer> NextAsync(CancellationToken token) => timers.Reader.ReadAsync(token);
}
