namespace Agni.Web.Access;

internal sealed record AttemptLimit(int Threshold, int LongestSeconds)
{
    internal static AttemptLimit PerNetwork { get; } = new(5, 900);

    internal static AttemptLimit PerAccount { get; } = new(50, 60);

    internal static AttemptLimit PerFactor { get; } = new(5, 900);

    internal TimeSpan Wait(IAccessTransaction transaction, string key, DateTimeOffset now)
    {
        if (transaction.Read<AttemptWindow>(key) is not { } window || window.Until <= now || window.Tries < Threshold)
            return TimeSpan.Zero;

        TimeSpan remaining = window.Until - now;
        TimeSpan delay = Delay(window.Tries);
        if (remaining <= delay)
            return remaining;

        Save(transaction, key, window.Tries, now);
        return delay;
    }

    internal void Count(IAccessTransaction transaction, string key, DateTimeOffset now) =>
        Save(transaction, key, Math.Min((transaction.Read<AttemptWindow>(key)?.Tries ?? 0) + 1, Threshold + 10), now);

    private void Save(IAccessTransaction transaction, string key, int tries, DateTimeOffset now)
    {
        DateTimeOffset until = now + Delay(tries);
        transaction.Write(key, new AttemptWindow(tries, until), until.AddHours(1));
    }

    private TimeSpan Delay(int tries) =>
        tries < Threshold ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(LongestSeconds, 2 << (tries - Threshold)));
}
