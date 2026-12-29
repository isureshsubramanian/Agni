using System.Net;
using Agni.TestRunner;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Tests.Encryption;

internal static class RequestTests
{
    [Test]
    private static Task Clear_text_only_redirects_an_empty_get_to_the_configured_site(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string What, string Method, string Target, long? Length, string? Header, bool? Body, string? Protocol, string? Location)[] rows =
        [
            ("normal request", "GET", "/hello", null, null, false, null, "https://own.example:8443/hello"),
            ("explicit empty body", "GET", "/a%20b", 0, null, false, null, "https://own.example:8443/a%20b"),
            ("state change", "POST", "/", null, null, false, null, null),
            ("different read method", "HEAD", "/", null, null, false, null, null),
            ("body", "GET", "/", 1, null, false, null, null),
            ("streamed body", "GET", "/", null, "Transfer-Encoding", false, null, null),
            ("unframed body", "GET", "/", null, null, true, null, null),
            ("credentials", "GET", "/", null, "Authorization", false, null, null),
            ("session cookie", "GET", "/", null, "Cookie", false, null, null),
            ("query data", "GET", "/?private=1", null, null, false, null, null),
            ("absolute target", "GET", "http://other.example/", null, null, false, null, null),
            ("relative authority", "GET", "//other.example/", null, null, false, null, null),
            ("backslash", "GET", "/\\other.example/", null, null, false, null, null),
            ("header injection", "GET", "/\r\nLocation: other", null, null, false, null, null),
            ("unknown body", "GET", "/", null, null, null, null, null),
            ("older HTTP", "GET", "/", null, null, false, "HTTP/1.0", null),
        ];
        foreach ((string what, string method, string target, long? length, string? header, bool? body, string? protocol, string? location) in rows)
        {
            DefaultHttpContext context = new();
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
            if (body is bool knownBody)
            {
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(knownBody));
            }

            HttpRequest request = context.Request;
            request.Method = method;
            request.Protocol = protocol ?? "HTTP/1.1";
            request.Host = new HostString("other.example");
            request.ContentLength = length;
            if (header is not null)
            {
                request.Headers[header] = "invented";
            }

            Check.Equal(location, PlainRequest.Redirect(request, "own.example", 8443), what);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Forwarding_stops_at_the_first_untrusted_hop_and_ignores_bad_headers(CancellationToken cancellationToken)
    {
        const string Proxy = "192.0.2.10";
        const string Second = "192.0.2.11";
        const string Visitor = "198.51.100.20";
        ForwardedTrust trust = new([IPAddress.Parse(Proxy), IPAddress.Parse(Second)]);
        cancellationToken.ThrowIfCancellationRequested();
        (string What, string Peer, string[] For, string[] Proto, string? Address, string? Scheme)[] rows =
        [
            ("one proxy", Proxy, [Visitor], ["https"], Visitor, "https"),
            ("trusted chain", Proxy, [$"{Visitor}, {Second}"], ["http"], Visitor, "http"),
            ("spoofed left prefix", Proxy, [$"203.0.113.30, {Visitor}, {Second}"], ["https"], Visitor, "https"),
            ("forged by direct peer", Visitor, ["203.0.113.30"], ["https"], null, null),
            ("all trusted", Proxy, [Second], ["https"], null, null),
            ("doubled addresses", Proxy, [Visitor, Second], ["https"], null, null),
            ("doubled schemes", Proxy, [Visitor], ["https", "https"], null, null),
            ("combined schemes", Proxy, [Visitor], ["https, http"], null, null),
            ("bad scheme", Proxy, [Visitor], ["ftp"], null, null),
            ("broken prefix", Proxy, [$"bad, {Visitor}"], ["https"], null, null),
            ("control in list", Proxy, [Visitor + "\r"], ["https"], null, null),
            ("empty hop", Proxy, [$"{Visitor}, "], ["https"], null, null),
            ("short IPv4", Proxy, ["127.1"], ["https"], null, null),
            ("address with port", Proxy, [$"{Visitor}:80"], ["https"], null, null),
            ("scoped address", Proxy, ["fe80::1%1"], ["https"], null, null),
            ("IPv6 address", Proxy, ["2001:db8::1"], ["https"], "2001:db8::1", "https"),
            ("mapped peer", "::ffff:" + Proxy, [Visitor], ["https"], Visitor, "https"),
            ("too many hops", Proxy, [string.Join(',', Enumerable.Repeat(Visitor, 17))], ["https"], null, null),
            ("too many characters", Proxy, [new string(' ', 1025) + Visitor], ["https"], null, null),
            ("missing scheme", Proxy, [Visitor], [], null, null),
        ];
        foreach ((string what, string peer, string[] addresses, string[] schemes, string? address, string? scheme) in rows)
        {
            HeaderDictionary headers = new() { ["X-Forwarded-For"] = addresses, ["X-Forwarded-Proto"] = schemes };
            ForwardedVisit? result = trust.Read(IPAddress.Parse(peer), headers);
            Check.Equal((address, scheme), (result?.Address.ToString(), result?.Scheme), what);
        }

        return Task.CompletedTask;
    }

    private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
}
