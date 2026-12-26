namespace Agni.Web.Access;

internal sealed record AttemptLimit(int Threshold, int LongestSeconds)
{
    internal static AttemptLimit PerNetwork { get; } = new(5, 900);

    internal static AttemptLimit PerBrowser { get; } = new(5, 900);

    internal static AttemptLimit PerSession { get; } = new(50, 60);

    internal static AttemptLimit PerFactor { get; } = new(5, 900);

    internal static AttemptLimit PerWrongKey { get; } = new(20, 900);

    internal async ValueTask<TimeSpan> WaitAsync(IAccessTransaction transaction, string key, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await transaction.FindCounterAsync(key, cancellationToken).ConfigureAwait(false) is not { } window ||
            window.Until <= now || window.Tries < Threshold)
            return TimeSpan.Zero;

        TimeSpan remaining = window.Until - now;
        TimeSpan delay = Delay(window.Tries);
        if (remaining <= delay)
            return remaining;

        await SaveAsync(transaction, key, window.Tries, now, cancellationToken).ConfigureAwait(false);
        return delay;
    }

    internal async ValueTask CountAsync(IAccessTransaction transaction, string key, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        AttemptWindow? window = await transaction.FindCounterAsync(key, cancellationToken).ConfigureAwait(false);
        await SaveAsync(transaction, key, Math.Min((window?.Tries ?? 0) + 1, Threshold + 10), now, cancellationToken)
            .ConfigureAwait(false);
    }

    private ValueTask SaveAsync(IAccessTransaction transaction, string key, int tries, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset until = now + Delay(tries);
        return transaction.WriteCounterAsync(key, new AttemptWindow(tries, until), until.AddHours(1), cancellationToken);
    }

    private TimeSpan Delay(int tries) =>
        tries < Threshold ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(LongestSeconds, 2 << (tries - Threshold)));
}
