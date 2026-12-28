using AgniWatch;

namespace AgniWeb.Front;

internal sealed class TrapAlarms(IEventLog log) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private Task last = Task.CompletedTask;

    public void Tell(Happening alarm)
    {
        lock (gate)
        {
            last = last.ContinueWith(_ => log.Write(alarm), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task waiting;
        lock (gate)
        {
            waiting = last;
        }

        await waiting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
