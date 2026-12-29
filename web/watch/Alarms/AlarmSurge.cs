namespace AgniWatch.Alarms;

internal sealed class AlarmSurge(Action<AlarmSurge.Episode> ended)
{
    public const int Window = 300;
    public const int Always = 300;
    private const int Size = 3600 + Window;
    private long[]? counts;
    private long[]? secondary;
    private long heldSecondary;
    private long second;
    private long recent;
    private long before;
    private Episode? past;
    private long low;
    private long held;

    public long Secondary => secondary?.Sum() ?? 0;
    public long Recent => recent;
    public long Before => before;
    public bool Loud => Opens(recent, before);
    public Episode? Unfinished { get; private set; }
    public DateTimeOffset? LowSince => low == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(low);

    public static bool Opens(long count, long baseline) =>
        count >= Always || count >= 20 && count >= 4.0 * baseline / 12 + 10;

    public void Add(DateTimeOffset at, long count, long other, DateTimeOffset? away)
    {
        long then = at.ToUnixTimeSeconds();
        Advance(then, away);
        long age = second - then;
        if (age >= Size)
        {
            return;
        }

        counts ??= new long[Size];
        int slot = Slot(then);
        long added = Math.Min(count, Alarm.MaxCount - counts[slot]);
        counts[slot] += added;
        if (other > 0 && age < Window)
        {
            secondary ??= new long[Window];
            secondary[slot % Window] += Math.Min(added, other);
        }

        if (past is not null && at > past.Last)
        {
            past = past with { Last = at };
        }

        recent += age < Window ? added : 0;
        before += age >= Window ? added : 0;
    }

    public void Hold(long count, long other)
    {
        held = Alarm.Add(held, count);
        heldSecondary = Alarm.Add(heldSecondary, other);
    }

    public void Drop() => held = heldSecondary = 0;

    public void Release(DateTimeOffset at, DateTimeOffset? away)
    {
        if (held > 0)
        {
            Add(at, held, heldSecondary, away);
            Drop();
        }
    }

    public void Finish(DateTimeOffset now, DateTimeOffset? away)
    {
        Release(now, away);
        long current = now.ToUnixTimeSeconds();
        Advance(current, away);
        if (away is { } since)
        {
            Observe(current, since.ToUnixTimeSeconds());
        }

        Unfinished = past?.Since > away ? past : null;
    }

    private void Advance(long now, DateTimeOffset? away)
    {
        if (now <= second)
        {
            return;
        }

        if (counts is null || second == 0 || now - second >= Size && away is null)
        {
            counts.AsSpan().Clear();
            secondary.AsSpan().Clear();
            second = now;
            recent = before = 0;
            return;
        }

        long? since = away?.ToUnixTimeSeconds();
        long last = Math.Min(now, second + Size + Window);
        while (second < last)
        {
            if (since is { } start)
            {
                Observe(second, start);
            }

            second++;
            int slot = Slot(second);
            long leaving = counts[Slot(second - Window)];
            recent -= leaving;
            before += leaving - counts[slot];
            counts[slot] = 0;
            if (secondary is not null)
            {
                secondary[slot % Window] = 0;
            }
        }

        second = now;
    }

    private void Observe(long now, long away)
    {
        if (past is null)
        {
            if (recent >= Always)
            {
                DateTimeOffset at = DateTimeOffset.FromUnixTimeSeconds(now);
                past = new(at, at, Math.Min(recent, Alarm.MaxCount), before, Secondary);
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
            if (past.Since.ToUnixTimeSeconds() > away && past.Count >= Always)
            {
                ended(past);
            }

            past = null;
        }
    }

    private static int Slot(long second) => (int)((second % Size + Size) % Size);

    internal sealed record Episode(DateTimeOffset Since, DateTimeOffset Last, long Count, long Baseline, long Secondary);
}
