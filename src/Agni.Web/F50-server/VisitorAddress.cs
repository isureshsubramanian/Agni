using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class VisitorAddress
{
    public static IPAddress Connected(HttpContext context)
    {
        IPAddress from = context.Connection.RemoteIpAddress ?? IPAddress.None;
        return from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
    }

    public static bool IsProxy(IPAddress address, IReadOnlyList<IPAddress> proxies) => proxies.Contains(address);

    public static IPAddress Of(HttpContext context, IReadOnlyList<IPAddress> proxies)
    {
        IPAddress from = Connected(context);
        if (!IsProxy(from, proxies))
        {
            return from;
        }

        string last = context.Request.Headers["X-Forwarded-For"].ToString().Split(',')[^1].Trim();
        if (!IPAddress.TryParse(last, out IPAddress? real))
        {
            return from;
        }

        return real.IsIPv4MappedToIPv6 ? real.MapToIPv4() : real;
    }

    public static bool IsVersion6(IPAddress address) => address.AddressFamily == AddressFamily.InterNetworkV6;

    public static string Network(IPAddress address, int bytesOfVersion6) =>
        IsVersion6(address) ? Convert.ToHexString(address.GetAddressBytes(), 0, bytesOfVersion6) : address.ToString();

    public static string Network64(IPAddress address) => Network(address, 8);

    public static string Network48(IPAddress address) => Network(address, 6);
}
