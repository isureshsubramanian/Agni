using System.Net;

namespace Agni.Web.Access;

internal sealed record PasswordAttemptKeys(string Network, string Account)
{
    internal static PasswordAttemptKeys For(string account, Guid credentialVersion, IPAddress? network)
    {
        string accountKey = "account:" + AccessTokens.DigestText(account);
        return new($"network:{NetworkName(network)}:{credentialVersion:N}:{accountKey}", accountKey);
    }

    internal async ValueTask<TimeSpan> ReserveAsync(IAccessTransaction transaction, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        TimeSpan networkWait = await AttemptLimit.PerNetwork.WaitAsync(transaction, Network, now, cancellationToken).ConfigureAwait(false);
        TimeSpan accountWait = await AttemptLimit.PerAccount.WaitAsync(transaction, Account, now, cancellationToken).ConfigureAwait(false);
        TimeSpan wait = networkWait > accountWait ? networkWait : accountWait;
        if (wait > TimeSpan.Zero)
            return wait;

        await AttemptLimit.PerNetwork.CountAsync(transaction, Network, now, cancellationToken).ConfigureAwait(false);
        await AttemptLimit.PerAccount.CountAsync(transaction, Account, now, cancellationToken).ConfigureAwait(false);
        return TimeSpan.Zero;
    }

    internal async ValueTask ClearAsync(IAccessTransaction transaction, CancellationToken cancellationToken)
    {
        await transaction.RemoveCounterAsync(Network, cancellationToken).ConfigureAwait(false);
        await transaction.RemoveCounterAsync(Account, cancellationToken).ConfigureAwait(false);
    }

    private static string NetworkName(IPAddress? network)
    {
        if (network is null)
            return "";

        IPAddress address = network.IsIPv4MappedToIPv6 ? network.MapToIPv4() : network;
        byte[] bytes = address.GetAddressBytes();
        return Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 6)));
    }
}
