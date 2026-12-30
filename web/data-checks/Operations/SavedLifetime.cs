namespace AgniWeb.Data.Checks;

internal static class SavedLifetime
{
    internal static long? End(DateTimeOffset verifiedStart, TimeSpan keep, DateTimeOffset now)
    {
        if (keep <= TimeSpan.Zero || keep.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            return null;
        }

        if (verifiedStart == default)
        {
            return null;
        }

        long startTicks = verifiedStart.UtcTicks;
        long ageTicks = now.UtcTicks - startTicks;

        if (ageTicks < 0 || ageTicks >= keep.Ticks)
        {
            return null;
        }

        if (keep.Ticks > DateTimeOffset.MaxValue.UtcTicks - startTicks)
        {
            return null;
        }

        long keepMilliseconds = keep.Ticks / TimeSpan.TicksPerMillisecond;

        long end = verifiedStart.ToUnixTimeMilliseconds() + keepMilliseconds;
        return end > now.ToUnixTimeMilliseconds() ? end : null;
    }
}
