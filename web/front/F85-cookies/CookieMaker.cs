using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal enum CookieSameSite
{
    Lax,
    Strict,
}

internal static class CookieMaker
{
    public static void Set(HttpResponse response, string name, string value, CookieSameSite sameSite, TimeSpan? lifetime, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(value);
        ArgumentNullException.ThrowIfNull(time);
        EnsureEncrypted(response);
        ValidateName(name);
        if (!CookieAlphabet.IsSafeValue(value))
        {
            throw new ArgumentException("Cookie value may use only A-Z, a-z, 0-9, '-', '_', and '.'.", nameof(value));
        }

        string sameSiteText = SameSiteText(sameSite);
        string header = lifetime is { } duration
            ? FormatPersistent(name, value, sameSiteText, duration, time)
            : $"{name}={value}; Path=/; Secure; HttpOnly; SameSite={sameSiteText}";
        if (header.Length > CookieAlphabet.MaxCookieBytes)
        {
            throw new ArgumentException($"The cookie exceeds the {CookieAlphabet.MaxCookieBytes}-byte limit.", nameof(value));
        }

        ApplyHeader(response, name, header);
    }

    public static void Delete(HttpResponse response, string name, CookieSameSite sameSite = CookieSameSite.Lax)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrEmpty(name);
        EnsureEncrypted(response);
        ValidateName(name);
        string sameSiteText = SameSiteText(sameSite);
        string header = $"{name}=; Path=/; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Secure; HttpOnly; SameSite={sameSiteText}";
        ApplyHeader(response, name, header);
    }

    private static string FormatPersistent(string name, string value, string sameSiteText, TimeSpan duration, TimeProvider time)
    {
        if (duration <= TimeSpan.Zero || duration > CookieAlphabet.MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Cookie lifetime must be positive and at most 365 days.");
        }

        long seconds = (long)Math.Ceiling(duration.TotalSeconds);
        DateTimeOffset expiresAt = time.GetUtcNow().AddSeconds(seconds);
        string expiresText = expiresAt.ToString("R", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{name}={value}; Path=/; Max-Age={seconds}; Expires={expiresText}; Secure; HttpOnly; SameSite={sameSiteText}");
    }

    private static void EnsureEncrypted(HttpResponse response)
    {
        if (!response.HttpContext.Request.IsHttps)
        {
            throw new InvalidOperationException("A cookie cannot be set on an unencrypted answer. Serve the request over HTTPS first.");
        }
    }

    private static void ValidateName(string name)
    {
        if (!CookieAlphabet.IsValidName(name))
        {
            throw new ArgumentException("Cookie name must start with '__Host-' and use only A-Z, a-z, 0-9, '-', and '_'.", nameof(name));
        }
    }

    private static string SameSiteText(CookieSameSite sameSite) => sameSite switch
    {
        CookieSameSite.Lax => "Lax",
        CookieSameSite.Strict => "Strict",
        _ => throw new ArgumentOutOfRangeException(nameof(sameSite), "Cookie SameSite must be Lax or Strict."),
    };

    private static void ApplyHeader(HttpResponse response, string name, string header)
    {
        string prefix = name + "=";
        StringValues existing = response.Headers.SetCookie;
        if (existing.Count == 0)
        {
            response.Headers.Append("Set-Cookie", header);
            return;
        }

        List<string> kept = new(existing.Count + 1);
        foreach (string? item in existing)
        {
            if (item is not null && !item.StartsWith(prefix, StringComparison.Ordinal))
            {
                kept.Add(item);
            }
        }

        kept.Add(header);
        response.Headers.SetCookie = new StringValues([.. kept]);
    }
}
