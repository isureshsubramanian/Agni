using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal sealed record CookieReadResult(IReadOnlyDictionary<string, string> Cookies, string? Reason);

internal static class CookieReader
{
    private static readonly CookieReadResult Empty = new(FrozenDictionary<string, string>.Empty, null);

    public static CookieReadResult Read(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Read(request.Headers.Cookie);
    }

    public static CookieReadResult Read(StringValues headerValues)
    {
        if (headerValues.Count == 0)
        {
            return Empty;
        }

        if (headerValues.Count > 1)
        {
            return Refused("multiple cookie headers");
        }

        string? raw = headerValues[0];
        if (string.IsNullOrEmpty(raw))
        {
            return Refused("empty cookie header");
        }

        if (raw.Length > CookieAlphabet.MaxHeaderBytes)
        {
            return Refused("cookie header too large");
        }

        Dictionary<string, string> parsed = new(StringComparer.Ordinal);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        while (index < raw.Length)
        {
            int semicolon = raw.IndexOf(';', index);
            int end = semicolon < 0 ? raw.Length : semicolon;
            ReadOnlySpan<char> pair = raw.AsSpan(index, end - index);
            if (index > 0 && pair.Length > 0 && pair[0] == ' ')
            {
                pair = pair[1..];
            }

            if (pair.IsEmpty)
            {
                return Refused("malformed cookie header");
            }

            if (pair.Length > CookieAlphabet.MaxCookieBytes)
            {
                return Refused("cookie too large");
            }

            int equals = pair.IndexOf('=');
            if (equals <= 0)
            {
                return Refused("malformed cookie header");
            }

            ReadOnlySpan<char> nameSpan = pair[..equals];
            if (!CookieAlphabet.IsNameBody(nameSpan))
            {
                return Refused("wrong cookie name alphabet");
            }

            ReadOnlySpan<char> valueSpan = pair[(equals + 1)..];
            if (!CookieAlphabet.IsSafeValue(valueSpan))
            {
                return Refused("wrong cookie value alphabet");
            }

            string name = nameSpan.ToString();
            if (!seen.Add(name))
            {
                return Refused("doubled cookie name");
            }

            if (parsed.Count >= CookieAlphabet.MaxCookies)
            {
                return Refused("too many cookies");
            }

            parsed.Add(name, valueSpan.ToString());
            if (semicolon < 0)
            {
                break;
            }

            index = semicolon + 1;
            if (index == raw.Length)
            {
                return Refused("malformed cookie header");
            }
        }

        return new CookieReadResult(parsed, null);
    }

    private static CookieReadResult Refused(string reason) => new(FrozenDictionary<string, string>.Empty, reason);
}
