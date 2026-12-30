using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal static class PlainRequest
{
    public const string Refusal = "This request cannot be sent over plain HTTP. Open the website with HTTPS and try again.";

    public static string? Redirect(HttpRequest request, string siteName, int port)
    {
        string? target = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        long? length = request.ContentLength;
        if (request.Protocol != "HTTP/1.1"
            || request.Method != "GET"
            || length is not (null or 0)
            || request.Headers.TryGetValue("Content-Length", out var declared) && (declared.Count != 1 || length is null)
            || request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody != false
            || request.Headers.ContainsKey("Transfer-Encoding")
            || request.Headers.ContainsKey("Authorization")
            || request.Headers.ContainsKey("Cookie")
            || target is not { Length: > 0 } || target[0] != '/'
            || target.StartsWith("//", StringComparison.Ordinal)
            || target.AsSpan().ContainsAny('?', '#', '\\')
            || target.Any(static letter => char.IsControl(letter) || char.IsWhiteSpace(letter))
            || Uri.CheckHostName(siteName) == UriHostNameType.Unknown
            || port is < 1 or > 65535)
        {
            return null;
        }

        UriBuilder site = new(Uri.UriSchemeHttps, siteName, port);
        string location = site.Uri.GetLeftPart(UriPartial.Authority) + target;
        return Uri.TryCreate(location, UriKind.Absolute, out Uri? checkedLocation)
            && checkedLocation.IsWellFormedOriginalString() ? location : null;
    }
}
