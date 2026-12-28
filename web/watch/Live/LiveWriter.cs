using System.Globalization;

namespace AgniWatch.Live;

public sealed class LiveWriter : IAsyncDisposable
{
    private const int FewestJudged = 20;
    private const int ChecksInARow = 3;
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2);

    private readonly LiveMeter meter;
    private readonly LiveFolder folder;
    private readonly IEventLog log;
    private readonly Func<bool> healthy;
    private readonly CancellationTokenSource stop = new();
    private readonly Task work;
    private readonly Lock gate = new();
    private long tracesWritten;
    private int missed;
    private int met;
    private bool slow;
    private volatile bool stopping;

    public LiveWriter(LiveMeter meter, LiveFolder folder, IEventLog log, Func<bool> healthy, TimeProvider time)
    {
        this.meter = meter;
        this.folder = folder;
        this.log = log;
        this.healthy = healthy;
        work = RunAsync(time);
    }

    public async ValueTask DisposeAsync()
    {
        if (stop.IsCancellationRequested)
        {
            return;
        }

        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Write(stopped: true);
        stop.Dispose();
    }

    public void TellStopping()
    {
        stopping = true;
        Write(stopped: true);
    }

    internal void JudgeTarget()
    {
        LiveCount count = meter.FiveMinutes();
        bool isMissed = count.Judged >= FewestJudged && count.InTime < meter.Target.Percent;
        missed = isMissed ? missed + 1 : 0;
        met = isMissed ? 0 : met + 1;
        if (!slow && missed == ChecksInARow || slow && met == ChecksInARow)
        {
            slow = !slow;
            log.Write(new Happening(slow ? Events.TooSlow : Events.FastAgain)
            {
                Detail = string.Create(CultureInfo.InvariantCulture, $"{count.InTime:0.0} of 100 answers within {meter.Target.Milliseconds} ms, planned are {meter.Target.Percent}"),
            });
        }
    }

    private async Task RunAsync(TimeProvider time)
    {
        Write(stopped: false);
        using PeriodicTimer timer = new(Often, time);
        while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
        {
            JudgeTarget();
            Write(stopping);
        }
    }

    private void Write(bool stopped)
    {
        lock (gate)
        {
            folder.Write(meter.Now(healthy(), stopped || stopping));
            long changes = meter.TraceChanges;
            if (changes != tracesWritten && folder.Write(meter.Traces()))
            {
                tracesWritten = changes;
            }
        }
    }
}
