namespace AgniWeb.Data.Checks;

internal sealed class NoticeSweep(TimeProvider time)
{
    internal const int BatchSize = 32;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(1);
    private readonly Lock gate = new();
    private long? lastSmallBatch;
    private bool running;

    internal bool TryBegin()
    {
        lock (gate)
        {
            if (running || lastSmallBatch is long start && time.GetElapsedTime(start) < Pause)
            {
                return false;
            }

            running = true;
            return true;
        }
    }

    internal void Complete(int removed)
    {
        lock (gate)
        {
            lastSmallBatch = removed == BatchSize ? null : time.GetTimestamp();
            running = false;
        }
    }
}
