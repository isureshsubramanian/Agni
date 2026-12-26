namespace Agni.Web.Access;

internal static class SharedGuesses
{
    internal const int PuzzleFrom = 50;
    private const int MostCounted = 1_000_000;
    private static readonly TimeSpan s_quiet = TimeSpan.FromHours(1);

    internal static async ValueTask<int> CountedAsync(IAccessTransaction transaction, string key, CancellationToken cancellationToken) =>
        (await transaction.FindCounterAsync(key, cancellationToken).ConfigureAwait(false))?.Tries ?? 0;

    internal static ValueTask WriteAsync(IAccessTransaction transaction, string key, int tries, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        transaction.WriteCounterAsync(key, new AttemptWindow(Math.Min(tries, MostCounted), now), now + s_quiet, cancellationToken);
}
