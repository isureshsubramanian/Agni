using System.Net;

namespace Agni.Web.Access;

internal sealed record PasswordAttemptKeys(string Network, string Account)
{
    internal static PasswordAttemptKeys For(string account, Guid credentialVersion, IPAddress? network)
    {
        string accountKey = "account:" + AccessTokens.DigestText(account);
        return new($"network:{NetworkName(network)}:{credentialVersion:N}:{accountKey}", accountKey);
    }

    internal TimeSpan Reserve(IAccessTransaction transaction, DateTimeOffset now)
    {
        TimeSpan networkWait = AttemptLimit.PerNetwork.Wait(transaction, Network, now);
        TimeSpan accountWait = AttemptLimit.PerAccount.Wait(transaction, Account, now);
        TimeSpan wait = networkWait > accountWait ? networkWait : accountWait;
        if (wait > TimeSpan.Zero)
            return wait;

        AttemptLimit.PerNetwork.Count(transaction, Network, now);
        AttemptLimit.PerAccount.Count(transaction, Account, now);
        return TimeSpan.Zero;
    }

    internal void Clear(IAccessTransaction transaction)
    {
        transaction.Remove<AttemptWindow>(Network);
        transaction.Remove<AttemptWindow>(Account);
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
