using System.Security.Cryptography;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class TrapAlarms(IEventLog log) : IAsyncDisposable
{
    private const int LeastWait = 300;
    private const int MostWait = 1500;
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stop = new();
    private Task last = Task.CompletedTask;

    public void Tell(Happening alarm)
    {
        lock (gate)
        {
            last = Task.WhenAll(last, WriteLaterAsync(alarm));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        Task waiting;
        lock (gate)
        {
            waiting = last;
        }

        await waiting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }

    private async Task WriteLaterAsync(Happening alarm)
    {
        await Task.Delay(RandomNumberGenerator.GetInt32(LeastWait, MostWait), stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        log.Write(alarm);
    }
}
