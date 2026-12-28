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
    private bool told;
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
        if (count.Judged < FewestJudged)
        {
            return;
        }

        bool isMissed = count.InTime < meter.Target.Percent;
        missed = isMissed ? missed + 1 : 0;
        met = isMissed ? 0 : met + 1;
        if (!slow && missed == ChecksInARow || slow && met == ChecksInARow)
        {
            slow = !slow;
            log.Write(new Happening(slow ? Events.TooSlow : Events.FastAgain)
            {
                Detail = string.Create(CultureInfo.InvariantCulture, $"{count.ShownInTime:0.0} of 100 answers within {meter.Target.Milliseconds} ms, planned are {meter.Target.Percent}"),
            });
        }
    }

    private async Task RunAsync(TimeProvider time)
    {
        Write(stopped: false);
        using PeriodicTimer timer = new(Often, time);
        while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
        {
            TryOnce();
        }
    }

    private void TryOnce()
    {
        Guard(JudgeTarget);
        Write(stopping);
    }

    private void Guard(Action act)
    {
        try
        {
            act();
        }
        catch (Exception problem)
        {
            Tell($"The live view had a problem: {problem.GetType().Name}.");
        }
    }

    private void Tell(string problem)
    {
        if (!told)
        {
            told = true;
            Console.Error.WriteLine($"{problem} The website goes on, but agniwatch now may be wrong.");
        }
    }

    private void Write(bool stopped) => Guard(() => WriteFiles(stopped));

    private void WriteFiles(bool stopped)
    {
        lock (gate)
        {
            if (!folder.Write(meter.Now(healthy(), stopped || stopping)))
            {
                Tell(folder.Problem);
            }

            long changes = meter.TraceChanges;
            if (changes == tracesWritten)
            {
                return;
            }

            if (folder.Write(meter.Traces()))
            {
                tracesWritten = changes;
            }
            else
            {
                Tell(folder.Problem);
            }
        }
    }
}
