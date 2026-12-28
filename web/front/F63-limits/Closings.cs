using System.Globalization;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class Closings : IDisposable
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private readonly SortedDictionary<string, int> counts = new(StringComparer.Ordinal);
    private readonly IEventLog log;
    private readonly TimeProvider time;
    private readonly ITimer timer;
    private long? written;
    private bool ended;

    public Closings(IEventLog log, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);
        this.log = log;
        this.time = time;
        timer = time.CreateTimer(_ => Write(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Count(string limit)
    {
        lock (gate)
        {
            if (ended)
            {
                return;
            }

            counts[limit] = counts.GetValueOrDefault(limit) + 1;
            if (counts.Count == 1 && counts[limit] == 1)
            {
                TimeSpan passed = written is { } last ? time.GetElapsedTime(last) : Pause;
                timer.Change(passed >= Pause ? TimeSpan.Zero : Pause - passed, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            Write();
            ended = true;
        }

        timer.Dispose();
    }

    private void Write()
    {
        lock (gate)
        {
            if (ended || counts.Count == 0)
            {
                return;
            }

            string each = string.Join(", ", counts.Select(static count => string.Create(CultureInfo.InvariantCulture, $"{count.Key} {count.Value}")));
            log.Write(new Happening(Events.LimitReached) { Detail = "connections closed: " + each });
            counts.Clear();
            written = time.GetTimestamp();
        }
    }
}
