using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class SafeHeaders
{
    public const string FilePolicy = "script-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";

    public static void Add(IHeaderDictionary headers)
    {
        headers["Strict-Transport-Security"] = "max-age=63072000; includeSubDomains";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        headers.XFrameOptions = "DENY";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "geolocation=(), camera=(), microphone=()";
        headers.CacheControl = "no-store";
    }

    public static void AddSharing(HttpContext context, IReadOnlyList<string> otherSites, IReadOnlyList<string> allowed)
    {
        string origin = context.Request.Headers.Origin.ToString();
        IHeaderDictionary headers = context.Response.Headers;
        headers.Vary = "Origin";
        if (origin.Length == 0 || !otherSites.Contains(origin, StringComparer.Ordinal))
        {
            return;
        }

        headers.AccessControlAllowOrigin = origin;
        headers.AccessControlAllowCredentials = "true";
        headers["Cross-Origin-Resource-Policy"] = "cross-origin";
        if (allowed.Count > 0)
        {
            headers.AccessControlAllowMethods = string.Join(", ", allowed);
            headers.AccessControlAllowHeaders = "Content-Type";
        }
    }
}
