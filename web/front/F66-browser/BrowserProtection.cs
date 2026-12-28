using System.Globalization;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal static class BrowserProtection
{
    private static readonly string[] OwnNames = ["localhost", "127.0.0.1", "[::1]"];

    private static readonly string NoFeatures = string.Join(", ", ((string[])
    [
        "accelerometer", "autoplay", "bluetooth", "camera", "clipboard-read", "clipboard-write", "display-capture", "encrypted-media",
        "fullscreen", "gamepad", "geolocation", "gyroscope", "hid", "idle-detection", "local-fonts", "magnetometer", "microphone", "midi",
        "payment", "picture-in-picture", "publickey-credentials-create", "publickey-credentials-get", "screen-wake-lock", "serial",
        "storage-access", "usb", "web-share", "window-management", "xr-spatial-tracking",
    ]).Select(static feature => feature + "=()"));

    public static void AddHeaders(HttpResponse response, bool everybody)
    {
        ArgumentNullException.ThrowIfNull(response);
        IHeaderDictionary headers = response.Headers;
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Permissions-Policy"] = NoFeatures;
        if (!everybody || response.HttpContext.Request.Headers.ContainsKey("Authorization"))
        {
            headers.CacheControl = "no-store";
        }
    }

    public static bool IsPublic(SiteAddress? address) =>
        address is { Access: SiteAddress.Everybody } && !address.Gives.Any(static field => field.Personal);

    public static Refusal? JudgeOrigin(HttpRequest request, int port)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Method is "GET" or "HEAD" ? JudgeReading(request.Headers) : JudgeChange(request.Headers, port);
    }

    private static Refusal? JudgeReading(IHeaderDictionary headers) =>
        IsOwnSite(headers) || Is(headers, "Sec-Fetch-Mode", "navigate") ? null : Foreign("another website reads in the background");

    private static Refusal? JudgeChange(IHeaderDictionary headers, int port)
    {
        if (!IsOwnSite(headers))
        {
            return Foreign("the browser names another website");
        }

        if (headers.ContainsKey("Origin"))
        {
            return IsOwnOrigin(headers.Origin, headers.Host, port) ? null : Foreign("the origin is not ours");
        }

        return headers.ContainsKey("Sec-Fetch-Site") || headers.ContainsKey("Authorization") ? null
            : new Refusal(403, "This request needs a key.", Events.OtherWebsite, "no origin and no key");
    }

    private static bool IsOwnSite(IHeaderDictionary headers) =>
        !headers.ContainsKey("Sec-Fetch-Site") || Is(headers, "Sec-Fetch-Site", "same-origin") || Is(headers, "Sec-Fetch-Site", "none");

    private static bool IsOwnOrigin(StringValues origin, StringValues host, int port) =>
        origin.Count == 1 && host.Count == 1
        && OwnNames.Any(name => origin[0] == string.Create(CultureInfo.InvariantCulture, $"http://{name}:{port}"))
        && string.Equals(origin[0], "http://" + host[0], StringComparison.OrdinalIgnoreCase);

    private static bool Is(IHeaderDictionary headers, string name, string value) =>
        headers.TryGetValue(name, out StringValues given) && given.Count == 1 && given[0] == value;

    private static Refusal Foreign(string detail) =>
        new(403, "This request came from another website.", Events.OtherWebsite, detail);
}
