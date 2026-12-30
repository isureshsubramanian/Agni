using System.Net;
using System.Net.Sockets;

namespace AgniWeb.Front;

internal static class ExternalAddress
{
    internal static bool Permitted(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsAllowedV4(address),
            AddressFamily.InterNetworkV6 => IsAllowedV6(address),
            _ => false,
        };
    }

    private static bool IsAllowedV4(IPAddress address)
    {
        Span<byte> b = stackalloc byte[4];
        if (!address.TryWriteBytes(b, out int written) || written != 4)
        {
            return false;
        }

        return b[0] switch
        {
            0 => false,
            10 => false,
            100 when (b[1] & 0xC0) == 64 => false,
            127 => false,
            169 when b[1] == 254 => false,
            172 when b[1] is >= 16 and <= 31 => false,
            192 when b[1] == 0 && b[2] is 0 or 2 => false,
            192 when b[1] == 88 && b[2] == 99 => false,
            192 when b[1] == 168 => false,
            198 when (b[1] & 0xFE) == 18 => false,
            198 when b[1] == 51 && b[2] == 100 => false,
            203 when b[1] == 0 && b[2] == 113 => false,
            >= 224 => false,
            _ => true,
        };
    }

    private static bool IsAllowedV6(IPAddress address)
    {
        if (address.ScopeId != 0 || address.IsIPv4MappedToIPv6)
        {
            return false;
        }

        Span<byte> b = stackalloc byte[16];
        if (!address.TryWriteBytes(b, out int written) || written != 16)
        {
            return false;
        }

        if ((b[0] & 0xE0) != 0x20)
        {
            return false;
        }

        if (b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0D && b[3] == 0xB8))
        {
            return false;
        }

        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return false;
        }

        if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0x00)
        {
            return false;
        }

        if ((b[8] & 0xFC) == 0x00 && b[9] == 0x00 && b[10] == 0x5E && b[11] == 0xFE)
        {
            return false;
        }

        return true;
    }
}
