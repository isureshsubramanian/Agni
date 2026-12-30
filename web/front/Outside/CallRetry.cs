namespace AgniWeb.Front;

internal static class CallRetry
{
    internal static TimeSpan? Delay(
        bool repeatable,
        bool transient,
        int retriesDone,
        int maxRetries,
        TimeSpan elapsed,
        TimeSpan timeout,
        TimeSpan planned,
        TimeSpan? requested)
    {
        if (!repeatable || !transient)
        {
            return null;
        }

        if (retriesDone < 0 || retriesDone >= maxRetries)
        {
            return null;
        }

        if (elapsed < TimeSpan.Zero || timeout <= TimeSpan.Zero || elapsed >= timeout)
        {
            return null;
        }

        if (planned < TimeSpan.Zero || requested < TimeSpan.Zero)
        {
            return null;
        }

        TimeSpan delay = requested is { } asked && asked > planned ? asked : planned;
        TimeSpan remaining = timeout - elapsed;

        return delay < remaining ? delay : null;
    }
}
