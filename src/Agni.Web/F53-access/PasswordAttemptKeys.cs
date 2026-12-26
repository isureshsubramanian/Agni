using System.Net;

namespace Agni.Web.Access;

internal sealed record PasswordAttemptKeys(string Network, string Account)
{
    internal const string Browser = "browser:";
    private const string Session = "session:";
    private const string Shared = "account:";

    internal bool IsKnownBrowser => Account.StartsWith(Browser, StringComparison.Ordinal);

    internal static PasswordAttemptKeys For(string account, Guid credentialVersion, IPAddress? network)
    {
        string accountKey = Shared + AccessTokens.DigestText(account);
        return new($"network:{NetworkName(network)}:{credentialVersion:N}:{accountKey}", accountKey);
    }

    internal PasswordAttemptKeys OfBrowser(string counter) => this with { Account = counter };

    internal PasswordAttemptKeys OfSession(string digest) => this with { Account = Session + digest };

    internal async ValueTask<PasswordReservation> ReserveAsync(IAccessTransaction transaction, DateTimeOffset now, SolvedPuzzle? solved,
        CancellationToken cancellationToken)
    {
        TimeSpan networkWait = await AttemptLimit.PerNetwork.WaitAsync(transaction, Network, now, cancellationToken).ConfigureAwait(false);
        if (!Account.StartsWith(Shared, StringComparison.Ordinal))
            return new(await ReserveOwnAsync(transaction, now, networkWait, cancellationToken).ConfigureAwait(false));

        int tries = await SharedGuesses.CountedAsync(transaction, Account, cancellationToken).ConfigureAwait(false);
        if (networkWait > TimeSpan.Zero)
            return new(networkWait);

        if (tries >= SharedGuesses.PuzzleFrom &&
            (solved is null || !await solved.UseAsync(transaction, now, cancellationToken).ConfigureAwait(false)))
            return new(TimeSpan.Zero, tries);

        await AttemptLimit.PerNetwork.CountAsync(transaction, Network, now, cancellationToken).ConfigureAwait(false);
        await SharedGuesses.WriteAsync(transaction, Account, tries + 1, now, cancellationToken).ConfigureAwait(false);
        return default;
    }

    internal async ValueTask ClearAsync(IAccessTransaction transaction, CancellationToken cancellationToken)
    {
        await transaction.RemoveCounterAsync(Network, cancellationToken).ConfigureAwait(false);
        bool underAttack = Account.StartsWith(Shared, StringComparison.Ordinal) &&
            await SharedGuesses.CountedAsync(transaction, Account, cancellationToken).ConfigureAwait(false) >= SharedGuesses.PuzzleFrom;
        if (!underAttack)
            await transaction.RemoveCounterAsync(Account, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<TimeSpan> ReserveOwnAsync(IAccessTransaction transaction, DateTimeOffset now, TimeSpan networkWait,
        CancellationToken cancellationToken)
    {
        AttemptLimit own = IsKnownBrowser ? AttemptLimit.PerBrowser : AttemptLimit.PerSession;
        TimeSpan ownWait = await own.WaitAsync(transaction, Account, now, cancellationToken).ConfigureAwait(false);
        TimeSpan wait = networkWait > ownWait ? networkWait : ownWait;
        if (wait > TimeSpan.Zero)
            return wait;

        await AttemptLimit.PerNetwork.CountAsync(transaction, Network, now, cancellationToken).ConfigureAwait(false);
        await own.CountAsync(transaction, Account, now, cancellationToken).ConfigureAwait(false);
        return TimeSpan.Zero;
    }

    internal static string NetworkName(IPAddress? network)
    {
        if (network is null)
            return "";

        IPAddress address = network.IsIPv4MappedToIPv6 ? network.MapToIPv4() : network;
        byte[] bytes = address.GetAddressBytes();
        return Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 6)));
    }
}
