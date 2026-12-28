using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace AgniWatch.Switches;

internal readonly record struct NetworkAddress(bool Wide, ulong Number)
{
    public static NetworkAddress Of(IPAddress address)
    {
        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetwork
            ? new(false, BinaryPrimitives.ReadUInt32BigEndian(bytes))
            : new(true, BinaryPrimitives.ReadUInt64BigEndian(bytes));
    }

    public static (string Target, bool Local) Read(string text)
    {
        bool group = text.EndsWith("/64", StringComparison.Ordinal);
        string address = group ? text[..^3] : text;
        if (address.Contains('%') || !IPAddress.TryParse(address, out IPAddress? ip)
            || (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != address)
            || (group && (ip.AddressFamily != AddressFamily.InterNetworkV6 || ip.IsIPv4MappedToIPv6)))
        {
            return ("", false);
        }

        NetworkAddress network = Of(ip);
        if (!network.Wide)
        {
            IPAddress single = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
            return (single.ToString(), IPAddress.IsLoopback(single));
        }

        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(bytes, network.Number);
        return (new IPAddress(bytes) + "/64", network == Of(IPAddress.IPv6Loopback));
    }

    public static NetworkAddress FromTarget(string target) =>
        Of(IPAddress.Parse(target.EndsWith("/64", StringComparison.Ordinal) ? target[..^3] : target));
}
