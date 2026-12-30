using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace Agni.AccountDemo;

internal sealed class AccountSite(string host, HttpClient client)
{
    private const string Root = "/agni-account";
    private const string Html = "text/html; charset=utf-8";
    private static readonly string[] RequestHeaders = ["Cookie", "Origin", "Sec-Fetch-Site", "Sec-Fetch-Mode", "Sec-Fetch-Dest", "Accept"];
    private static readonly string[] ResponseHeaders =
    [
        "Set-Cookie", "Retry-After", "Clear-Site-Data", "X-Request-Number", "Content-Security-Policy", "Referrer-Policy",
        "X-Content-Type-Options", "Cross-Origin-Resource-Policy", "Cross-Origin-Opener-Policy", "Permissions-Policy",
    ];
    private static readonly string PageFeatures = string.Join(", ", ((string[])
    [
        "accelerometer", "autoplay", "bluetooth", "camera", "clipboard-read", "clipboard-write", "display-capture", "encrypted-media",
        "fullscreen", "gamepad", "geolocation", "gyroscope", "hid", "idle-detection", "local-fonts", "magnetometer", "microphone", "midi",
        "payment", "picture-in-picture", "publickey-credentials-create", "publickey-credentials-get", "screen-wake-lock", "serial",
        "storage-access", "usb", "web-share", "window-management", "xr-spatial-tracking",
    ]).Select(static feature => feature + (feature.StartsWith("publickey-credentials-", StringComparison.Ordinal) ? "=(self)" : "=()")));

    internal async Task HandleAsync(HttpContext context, CancellationToken cancellationToken)
    {
        HttpRequest request = context.Request;
        HttpResponse response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        if (request.Headers.Host is not [string name] || name != host)
        {
            response.StatusCode = 421;
            return;
        }

        string? target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (target is null || target != request.Path.Value || request.Protocol != "HTTP/1.1"
            || request.Headers.ContainsKey("Content-Encoding") || request.Headers.ContainsKey("Authorization")
            || request.Headers.ContainsKey("Transfer-Encoding") || (request.Method == "GET" && request.ContentLength > 0))
        {
            response.StatusCode = 400;
            return;
        }

        if (request.Method == "GET" && target is not ("/mine" or "/waiting"))
        {
            await PageAsync(response, target, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (request.Method != "GET" && (request.Method != "POST" || !Operation(target)))
        {
            response.StatusCode = 404;
            return;
        }

        using HttpRequestMessage message = new(request.Method == "GET" ? HttpMethod.Get : HttpMethod.Post, target);
        message.Headers.Host = name;
        foreach (string header in RequestHeaders)
        {
            if (request.Headers.TryGetValue(header, out StringValues values)
                && (values is not [string value] || !message.Headers.TryAddWithoutValidation(header, value)))
            {
                response.StatusCode = 400;
                return;
            }
        }

        if (request.Method == "POST")
        {
            if (request.ContentLength is not (> 0 and <= 65536) || request.Headers.ContentType is not ["application/json"])
            {
                response.StatusCode = 400;
                return;
            }

            message.Content = new StreamContent(request.Body);
            message.Content.Headers.ContentLength = request.ContentLength;
            message.Content.Headers.ContentType = new("application/json");
        }

        await RelayAsync(response, message, cancellationToken).ConfigureAwait(false);
    }

    private static bool Operation(string target) =>
        target.StartsWith(Root + "/", StringComparison.Ordinal) && target[(Root.Length + 1)..] is
            "status" or "enroll-options" or "enroll" or "options" or "sign-in" or "second" or "enroll-second"
            or "sign-out" or "fresh-options" or "fresh" or "add" or "end-all" or "end-other";

    private static async Task PageAsync(HttpResponse response, string path, CancellationToken cancellationToken)
    {
        (string file, string type, int status) = path switch
        {
            Root => ("index.html", Html, 200),
            Root + "/style" => ("account.css", "text/css; charset=utf-8", 200),
            Root + "/script" => ("account.js", "text/javascript; charset=utf-8", 200),
            _ => ("missing.html", Html, 404),
        };
        response.StatusCode = status;
        response.ContentType = type;
        response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
        response.Headers["Referrer-Policy"] = "same-origin";
        response.Headers["Permissions-Policy"] = PageFeatures;
        using Stream resource = typeof(AccountSite).Assembly.GetManifestResourceStream(file) ?? throw new InvalidOperationException();
        response.ContentLength = resource.Length;
        await resource.CopyToAsync(response.Body, cancellationToken).ConfigureAwait(false);
    }

    private async Task RelayAsync(HttpResponse response, HttpRequestMessage message, CancellationToken cancellationToken)
    {
        HttpResponseMessage reply;
        try
        {
            reply = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            response.StatusCode = 502;
            response.ContentType = "application/problem+json; charset=utf-8";
            await response.WriteAsync("""{"status":502,"title":"Account service unavailable."}""", cancellationToken).ConfigureAwait(false);
            return;
        }

        using (reply)
        {
            if (reply.StatusCode != System.Net.HttpStatusCode.NoContent
                && reply.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/problem+json"))
            {
                response.StatusCode = 502;
                return;
            }

            response.StatusCode = (int)reply.StatusCode;
            foreach (string header in ResponseHeaders)
            {
                if (reply.Headers.NonValidated.TryGetValues(header, out var values))
                {
                    response.Headers[header] = values.ToArray();
                }
            }

            if (reply.StatusCode != System.Net.HttpStatusCode.NoContent)
            {
                response.ContentType = reply.Content.Headers.ContentType!.ToString();
                response.ContentLength = reply.Content.Headers.ContentLength;
                await reply.Content.CopyToAsync(response.Body, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
