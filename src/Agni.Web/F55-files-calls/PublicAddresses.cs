using System.Net;
using System.Net.Sockets;

namespace Agni.Web;

internal static class PublicAddresses
{
    private static readonly IPNetwork s_publicV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] s_excluded =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
            "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
            "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
            "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20",
        }.Select(IPNetwork.Parse),
    ];

    internal static bool Contains(IPAddress address) =>
        (address.AddressFamily == AddressFamily.InterNetwork ||
         (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
          s_publicV6.Contains(address))) &&
        !s_excluded.Any(network => network.Contains(address));
}
