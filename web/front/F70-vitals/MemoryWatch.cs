namespace AgniWeb.Front;

internal sealed class MemoryWatch(long most, Func<long> used, Action clean, Func<double> machineLoad, TimeProvider time)
{
    private const double MachineFull = 0.95;
    private const long LeastLimit = 512L * 1024 * 1024;
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Clean = TimeSpan.FromSeconds(3);

    private readonly Lock gate = new();
    private long? lookedAt;
    private long? cleanedAt;
    private bool low;

    public long Most => most;

    public long Used => used();

    private static long Planned(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return (64L * 1024 * 1024) + (settings.Connections * 64L * 1024) + (settings.Copies * 4L * (settings.BodyBytes + settings.AnswerBytes));
    }

    public static long Limit(Settings settings, long available) => Math.Min(available / 4 * 3, Math.Max(LeastLimit, 2 * Planned(settings)));

    public static MemoryWatch OfThisProgram(Settings settings) => new(Limit(settings, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes), static () => GC.GetTotalMemory(false),
        static () => GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false), LoadOfMachine, TimeProvider.System);

    public bool HasRoom()
    {
        lock (gate)
        {
            if (lookedAt is { } last && time.GetElapsedTime(last) < Look)
            {
                return !low;
            }

            lookedAt = time.GetTimestamp();
            low = IsLow();
            return !low;
        }
    }

    private bool IsLow()
    {
        if (machineLoad() >= MachineFull)
        {
            return true;
        }

        long limit = low ? most / 10 * 9 : most;
        if (used() < limit)
        {
            return false;
        }

        if (cleanedAt is { } last && time.GetElapsedTime(last) < Clean)
        {
            return low;
        }

        clean();
        cleanedAt = time.GetTimestamp();
        return used() >= limit;
    }

    private static double LoadOfMachine()
    {
        if (OperatingSystem.IsMacOS())
        {
            return 0;
        }

        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.Any);
        return info.TotalAvailableMemoryBytes == 0 ? 0 : (double)info.MemoryLoadBytes / info.TotalAvailableMemoryBytes;
    }
}
