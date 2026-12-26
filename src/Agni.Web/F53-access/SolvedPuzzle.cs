namespace Agni.Web.Access;

internal sealed record SolvedPuzzle(string Key, DateTimeOffset Expires)
{
    private static readonly TimeSpan s_clockDifference = TimeSpan.FromMinutes(10);

    internal async ValueTask<bool> UseAsync(IAccessTransaction transaction, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await transaction.FindCounterAsync(Key, cancellationToken).ConfigureAwait(false) is not null)
            return false;

        await transaction.WriteCounterAsync(Key, new AttemptWindow(1, now), Expires + s_clockDifference, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
