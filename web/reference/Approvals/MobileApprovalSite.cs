using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgniWeb.Data.Checks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Agni.ApprovalDemo;

public static class MobileApprovalSite
{
    public static async Task RunAsync(ChangeReview review, X509Certificate2 certificate, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        cancellationToken.ThrowIfCancellationRequested();
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 96 * 1024;
            options.Limits.MaxConcurrentConnections = 32;
            options.Limits.MaxRequestHeadersTotalSize = 16384;
            options.Listen(IPAddress.Loopback, port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1;
                listener.UseHttps(https =>
                {
                    https.ServerCertificate = certificate;
                    https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                });
            });
        });
        await using WebApplication app = builder.Build();
        string host = "localhost:" + port.ToString(CultureInfo.InvariantCulture);
        app.Run(context => HandleAsync(context, host, review, context.RequestAborted));
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            using CancellationTokenSource shutdown = new(TimeSpan.FromSeconds(5));
            await app.StopAsync(shutdown.Token).ConfigureAwait(false);
        }
    }

    private static async Task HandleAsync(HttpContext context, string host, ChangeReview review, CancellationToken cancellationToken)
    {
        HttpRequest request = context.Request;
        HttpResponse response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Permissions-Policy"] = "publickey-credentials-get=(self), publickey-credentials-create=(), camera=(), microphone=(), geolocation=()";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        string? target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (!request.IsHttps || request.Headers.Host is not [string name] || name != host
            || target != request.Path.Value || request.Headers.ContainsKey("Authorization")
            || request.Headers.ContainsKey("Content-Encoding") || request.Headers.ContainsKey("Transfer-Encoding"))
        {
            response.StatusCode = 400;
            return;
        }

        if (request.Method == "GET" && request.ContentLength is null or 0 && target is "/" or "/review.css" or "/start.js" or "/review.js")
        {
            string file = target == "/" ? "index.html" : target[1..];
            response.ContentType = file switch
            {
                "index.html" => "text/html; charset=utf-8",
                "review.css" => "text/css; charset=utf-8",
                _ => "text/javascript; charset=utf-8",
            };
            await using Stream resource = typeof(MobileApprovalSite).Assembly.GetManifestResourceStream(file)
                ?? throw new InvalidDataException();
            await resource.CopyToAsync(response.Body, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (request.Method != "POST" || target is not ("/start" or "/finish")
            || request.Headers.Origin is not [string origin] || origin != "https://" + host
            || request.Headers["Sec-Fetch-Site"] is not ["same-origin"] || request.ContentType != "application/json"
            || request.ContentLength is not (> 0 and <= 96 * 1024))
        {
            response.StatusCode = 403;
            return;
        }

        try
        {
            byte[] input = new byte[(int)request.ContentLength.Value];
            await request.Body.ReadExactlyAsync(input, cancellationToken).ConfigureAwait(false);
            ReviewStep? result = null;
            if (target == "/start" && input.AsSpan().SequenceEqual("{}"u8))
            {
                result = await review.StartAsync(context, cancellationToken).ConfigureAwait(false);
            }
            else if (target == "/finish" && JsonSerializer.Deserialize(input, ReviewJson.Default.Answer) is { } answer
                && answer.Credential.ValueKind == JsonValueKind.Object)
            {
                result = await review.FinishAsync(context, answer.Step, answer.Handle, answer.Credential.GetRawText(),
                    cancellationToken).ConfigureAwait(false);
            }

            if (result is null)
            {
                response.StatusCode = 403;
                return;
            }

            response.ContentType = "application/json";
            await JsonSerializer.SerializeAsync(response.Body, result, ReviewJson.Default.ReviewStep, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or DbException or JsonException or InvalidDataException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (response.HasStarted)
            {
                context.Abort();
                return;
            }

            response.StatusCode = 400;
        }
    }
}

internal sealed record Answer(string Step, string Handle, JsonElement Credential);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Answer))]
[JsonSerializable(typeof(ReviewStep))]
internal sealed partial class ReviewJson : JsonSerializerContext;
