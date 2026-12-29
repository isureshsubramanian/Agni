namespace AgniWatch.Live;

internal sealed class LiveSeries
{
    private const int Slots = 60;
    private const int SlotSeconds = 5;
    private const int SlotsInMinute = 60 / SlotSeconds;
    private static readonly LiveCount Empty = LiveCount.None with { Replies = 0 };
    private readonly Lock gate = new();
    private readonly LiveCount?[] slots = new LiveCount?[Slots];
    private readonly long[] stamps = new long[Slots];

    public LiveCount All { get; private set; } = Empty;

    public LiveCount Minute(long now) => Sum(now, SlotsInMinute);

    public LiveCount FiveMinutes(long now) => Sum(now, Slots);

    public static long SlotOf(TimeSpan passed) => 1 + (long)passed.TotalSeconds / SlotSeconds;

    public void Add(LiveCount one, long now)
    {
        lock (gate)
        {
            All = All.With(one);
            int at = (int)(now % Slots);
            slots[at] = stamps[at] == now && slots[at] is { } before ? before.With(one) : one;
            stamps[at] = now;
        }
    }

    private LiveCount Sum(long now, int newest)
    {
        lock (gate)
        {
            LiveCount sum = Empty;
            for (int at = 0; at < Slots; at++)
            {
                sum = slots[at] is { } slot && stamps[at] > now - newest && stamps[at] <= now ? sum.With(slot) : sum;
            }

            return sum;
        }
    }
}
