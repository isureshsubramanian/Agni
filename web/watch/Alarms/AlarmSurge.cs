namespace AgniWatch.Alarms;

internal sealed class AlarmSurge
{
    public const int Window = 300;
    public const int Always = 300;
    private const int Size = 3600 + Window;
    private readonly long[] counts = new long[Size];
    private long second;
    private long recent;
    private long before;
    private Episode? past;
    private long low;
    private long held;

    public long Recent => recent;
    public long Before => before;
    public bool Loud => Opens(recent, before);
    public Episode? Unfinished { get; private set; }
    public DateTimeOffset? LowSince => low == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(low);

    public static bool Opens(long count, long baseline) =>
        count >= Always || count >= 20 && count >= 4.0 * baseline / 12 + 10;

    public void Add(DateTimeOffset at, long count, DateTimeOffset? away, Action<Episode> ended)
    {
        long then = at.ToUnixTimeSeconds();
        Advance(then, away, ended);
        long age = second - then;
        if (age >= Size)
        {
            return;
        }

        int slot = Slot(then);
        long added = Math.Min(count, Alarm.MaxCount - counts[slot]);
        counts[slot] += added;
        if (past is not null && at > past.Last)
        {
            past = past with { Last = at };
        }

        if (age < Window)
        {
            recent += added;
        }
        else
        {
            before += added;
        }
    }

    public void Hold(long count) => held = Alarm.Add(held, count);

    public void Drop() => held = 0;

    public void Release(DateTimeOffset at, DateTimeOffset? away, Action<Episode> ended)
    {
        if (held > 0)
        {
            Add(at, held, away, ended);
            held = 0;
        }
    }

    public void Finish(DateTimeOffset now, DateTimeOffset? away, Action<Episode> ended)
    {
        Release(now, away, ended);
        Advance(now.ToUnixTimeSeconds(), away, ended);
        Unfinished = null;
        if (away is { } since)
        {
            Observe(now.ToUnixTimeSeconds(), since.ToUnixTimeSeconds(), ended);
            if (past is not null && past.Since > since)
            {
                Unfinished = past;
            }
        }
    }

    private void Advance(long now, DateTimeOffset? away, Action<Episode> ended)
    {
        if (now <= second)
        {
            return;
        }

        if (second == 0 || now - second >= Size && away is null)
        {
            Array.Clear(counts);
            second = now;
            recent = before = 0;
            return;
        }

        long last = Math.Min(now, second + Size + Window);
        while (second < last)
        {
            if (away is { } since)
            {
                Observe(second, since.ToUnixTimeSeconds(), ended);
            }

            second++;
            long leaving = counts[Slot(second - Window)];
            long forgotten = counts[Slot(second - Size)];
            recent -= leaving;
            before += leaving - forgotten;
            counts[Slot(second)] = 0;
        }

        second = now;
    }

    private void Observe(long now, long away, Action<Episode> ended)
    {
        if (past is null)
        {
            if (recent >= Always)
            {
                past = new(DateTimeOffset.FromUnixTimeSeconds(now), DateTimeOffset.FromUnixTimeSeconds(now), Math.Min(recent, Alarm.MaxCount), before);
                low = 0;
            }
        }
        else if (recent * 2 >= past.Count || recent >= Always)
        {
            low = 0;
        }
        else if (low == 0)
        {
            low = now;
        }
        else if (now - low >= Window)
        {
            if (past.Since.ToUnixTimeSeconds() > away && past.Count >= 300)
            {
                ended(past);
            }

            past = null;
        }
    }

    private static int Slot(long second) => (int)((second % Size + Size) % Size);

    internal sealed record Episode(DateTimeOffset Since, DateTimeOffset Last, long Count, long Baseline);
}
