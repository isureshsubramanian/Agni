using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class SafeRedirect
{
    private const string HttpsPrefix = "https://";
    private const int MaxTargetLength = 4_096;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly HashSet<(string Host, int Port)> allowedSites;

    public SafeRedirect(IEnumerable<string>? allowedSites = null)
    {
        this.allowedSites = new HashSet<(string Host, int Port)>(SiteComparer.Instance);
        if (allowedSites is null)
        {
            return;
        }

        foreach (string site in allowedSites)
        {
            this.allowedSites.Add(ParseAllowedSite(site));
        }
    }

    public bool TryCheck(string? target, out string safeTarget, out string reason)
    {
        safeTarget = string.Empty;
        if (string.IsNullOrEmpty(target))
        {
            reason = "empty redirect address";
            return false;
        }

        if (target.Length > MaxTargetLength)
        {
            reason = "redirect address too long";
            return false;
        }

        if (HasBadCharacters(target, out reason))
        {
            return false;
        }

        if (target[0] == '/')
        {
            if (target.Length >= 2 && (target[1] == '/' || target[1] == '\\'))
            {
                reason = "redirect to another host";
                return false;
            }

            if (!IsValidRelativeTarget(target.AsSpan(), out reason))
            {
                return false;
            }

            safeTarget = target;
            return true;
        }

        if (!IsValidExternalTarget(target, out reason))
        {
            return false;
        }

        safeTarget = target;
        return true;
    }

    public Refusal? AfterChange(HttpResponse response, string? target) => ApplyStatus(response, target, StatusCodes.Status303SeeOther);

    public Refusal? AfterRead(HttpResponse response, string? target) => ApplyStatus(response, target, StatusCodes.Status302Found);

    public Refusal? Apply(HttpResponse response, string? target)
    {
        ArgumentNullException.ThrowIfNull(response);
        string method = response.HttpContext.Request.Method;
        int status = HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            ? StatusCodes.Status302Found
            : StatusCodes.Status303SeeOther;
        return ApplyStatus(response, target, status);
    }

    private Refusal? ApplyStatus(HttpResponse response, string? target, int status)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!TryCheck(target, out string safeTarget, out string reason))
        {
            return new Refusal(400, "This redirect address is not allowed.", Events.RequestNotClear, reason);
        }

        response.StatusCode = status;
        response.Headers.Location = safeTarget;
        return null;
    }

    private bool IsValidExternalTarget(string target, out string reason)
    {
        if (!target.StartsWith(HttpsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            reason = "scheme not allowed";
            return false;
        }

        if (allowedSites.Count == 0)
        {
            reason = "external redirect not allowed";
            return false;
        }

        int afterScheme = HttpsPrefix.Length;
        int endOfAuthority = target.AsSpan(afterScheme).IndexOfAny('/', '?', '#');
        ReadOnlySpan<char> authority = endOfAuthority < 0
            ? target.AsSpan(afterScheme)
            : target.AsSpan(afterScheme, endOfAuthority);
        if (authority.IsEmpty || authority.Contains('@') || authority.Contains('%'))
        {
            reason = "user part not allowed in redirect";
            return false;
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !allowedSites.Contains((uri.IdnHost, uri.Port)))
        {
            reason = "redirect site not in fixed list";
            return false;
        }

        if (endOfAuthority < 0)
        {
            reason = string.Empty;
            return true;
        }

        ReadOnlySpan<char> remainder = target.AsSpan(afterScheme + endOfAuthority);
        return IsValidRelativeTarget(remainder, out reason);
    }

    private static bool HasBadCharacters(string target, out string reason)
    {
        foreach (char character in target)
        {
            if (character == '\\')
            {
                reason = "backslash not allowed in redirect";
                return true;
            }

            if (char.IsControl(character) || character == ' ' || character > 0x7E)
            {
                reason = "disallowed character in redirect";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static bool IsValidRelativeTarget(ReadOnlySpan<char> target, out string reason)
    {
        int fragmentAt = target.IndexOf('#');
        ReadOnlySpan<char> beforeFragment = fragmentAt < 0 ? target : target[..fragmentAt];
        int queryAt = beforeFragment.IndexOf('?');
        ReadOnlySpan<char> path = queryAt < 0 ? beforeFragment : beforeFragment[..queryAt];

        if (!path.IsEmpty && !IsValidPath(path, out reason))
        {
            return false;
        }

        if (queryAt >= 0 && !IsValidQueryOrFragment(beforeFragment[(queryAt + 1)..], out reason))
        {
            return false;
        }

        if (fragmentAt >= 0 && !IsValidQueryOrFragment(target[(fragmentAt + 1)..], out reason))
        {
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool IsValidPath(ReadOnlySpan<char> path, out string reason)
    {
        if (path[0] != '/' || path.Contains("//", StringComparison.Ordinal))
        {
            reason = "invalid redirect path";
            return false;
        }

        if (path.Contains('@'))
        {
            reason = "user part not allowed in redirect";
            return false;
        }

        byte[] decoded = new byte[path.Length];
        int length = 0;
        int segmentStart = 0;
        for (int i = 0; i < path.Length; i++)
        {
            char character = path[i];
            if (character == '/')
            {
                if (IsDotSegment(decoded.AsSpan(segmentStart, length - segmentStart)))
                {
                    reason = "dot segment not allowed in redirect";
                    return false;
                }

                decoded[length++] = (byte)'/';
                segmentStart = length;
                continue;
            }

            int octet = character;
            if (character == '%')
            {
                octet = ReadEscape(path, ref i);
                if (octet < 0x20 || octet == 0x7F)
                {
                    reason = "control character escape in redirect";
                    return false;
                }

                if (octet is '/' or '\\')
                {
                    reason = "coded slash not allowed in redirect";
                    return false;
                }

                if (octet == '@')
                {
                    reason = "user part not allowed in redirect";
                    return false;
                }
            }

            decoded[length++] = (byte)octet;
        }

        if (IsDotSegment(decoded.AsSpan(segmentStart, length - segmentStart)))
        {
            reason = "dot segment not allowed in redirect";
            return false;
        }

        if (!IsUtf8(decoded.AsSpan(0, length)))
        {
            reason = "invalid text in redirect path";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool IsValidQueryOrFragment(ReadOnlySpan<char> text, out string reason)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '%')
            {
                int octet = ReadEscape(text, ref i);
                if (octet < 0x20 || octet == 0x7F)
                {
                    reason = "control character escape in redirect";
                    return false;
                }
            }
        }

        reason = string.Empty;
        return true;
    }

    private static int ReadEscape(ReadOnlySpan<char> text, ref int index)
    {
        if (text.Length - index < 3)
        {
            return -1;
        }

        int high = HexDigit(text[index + 1]);
        int low = HexDigit(text[index + 2]);
        index += 2;
        return high < 0 || low < 0 ? -1 : (high << 4) | low;
    }

    private static int HexDigit(char digit) => digit switch
    {
        >= '0' and <= '9' => digit - '0',
        >= 'A' and <= 'F' => digit - 'A' + 10,
        >= 'a' and <= 'f' => digit - 'a' + 10,
        _ => -1,
    };

    private static bool IsDotSegment(ReadOnlySpan<byte> segment) =>
        segment.SequenceEqual("."u8) || segment.SequenceEqual(".."u8);

    private static bool IsUtf8(ReadOnlySpan<byte> decoded)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(decoded);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static (string Host, int Port) ParseAllowedSite(string site)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(site);
        if (!site.StartsWith(HttpsPrefix, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(site, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("Allowed redirect site must be an https origin such as https://example.com.", nameof(site));
        }

        return (uri.IdnHost, uri.Port);
    }

    private sealed class SiteComparer : IEqualityComparer<(string Host, int Port)>
    {
        public static SiteComparer Instance { get; } = new();

        public bool Equals((string Host, int Port) x, (string Host, int Port) y) =>
            x.Port == y.Port && string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Host, int Port) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Host), obj.Port);
    }
}
