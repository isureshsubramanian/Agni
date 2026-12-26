using Microsoft.AspNetCore.Http;

namespace Agni.Web.Access;

public static class AccessCookies
{
    public const string SessionName = "__Host-session";
    public const string ChallengeName = "__Host-step";
    public const string KnownBrowserName = "__Host-known";

    public static CookieOptions SessionOptions() => new()
    {
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    };

    public static CookieOptions ChallengeOptions() => new()
    {
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Path = "/"
    };

    public static CookieOptions KnownBrowserOptions() => new()
    {
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = KnownBrowsers.Life
    };

    internal static string? Read(IEnumerable<string?> headers, string name)
    {
        string? value = null;
        foreach (string? header in headers)
        {
            if (string.IsNullOrEmpty(header))
                continue;

            foreach (Range range in header.AsSpan().Split(';'))
            {
                ReadOnlySpan<char> pair = header.AsSpan()[range];
                int separator = pair.IndexOf('=');
                ReadOnlySpan<char> candidate = (separator < 0 ? pair : pair[..separator]).Trim(" \t");
                if (!candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (value is not null || separator < 0 || !candidate.SequenceEqual(name))
                    return null;

                value = pair[(separator + 1)..].Trim().ToString();
            }
        }

        return value;
    }
}
