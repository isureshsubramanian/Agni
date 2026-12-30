using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal sealed record ForwardedVisit(IPAddress Address, string Scheme);

internal sealed class ForwardedTrust(IEnumerable<IPAddress> addresses)
{
    private readonly HashSet<IPAddress> trusted = new(addresses.Select(Normalize));

    public ForwardedVisit? Read(IPAddress? peer, IHeaderDictionary headers)
    {
        if (peer is null || !trusted.Contains(Normalize(peer))
            || headers["X-Forwarded-For"] is not StringValues { Count: 1 } from
            || from[0] is not { Length: > 0 and <= 1024 } line
            || line.Any(static letter => !char.IsAsciiHexDigit(letter) && letter is not ('.' or ':' or ',' or ' ' or '\t'))
            || headers["X-Forwarded-Proto"] is not StringValues { Count: 1 } proto
            || proto[0] is not ("https" or "http"))
        {
            return null;
        }

        Span<Range> parts = stackalloc Range[17];
        int count = line.AsSpan().Split(parts, ',', StringSplitOptions.TrimEntries);
        if (count > 16)
        {
            return null;
        }

        IPAddress? visitor = null;
        for (int index = count - 1; index >= 0; index--)
        {
            ReadOnlySpan<char> part = line.AsSpan()[parts[index]];
            if (part.IsEmpty || part.ContainsAny('%', '[', ']')
                || !IPAddress.TryParse(part, out IPAddress? address)
                || (address.AddressFamily == AddressFamily.InterNetwork && !part.SequenceEqual(address.ToString())))
            {
                return null;
            }

            IPAddress normalized = Normalize(address);
            if (visitor is null && !trusted.Contains(normalized))
            {
                visitor = normalized;
            }
        }

        return visitor is null ? null : new(visitor, proto[0]!);
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
