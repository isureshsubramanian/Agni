using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgniWeb.Tests.Request;

internal static class RequestTests
{
    [Test]
    private static async Task Framing_requires_crlf_and_a_single_length(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        string host = $"Host: localhost:{site.Port}";
        const string note = """{"title":"a","count":3}""";
        string[] malformed =
        [
            "Content-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n",
            "Content-Length: 0\r\nContent-Length: 0\r\n\r\n",
            "Content-Length: +0\r\n\r\n",
            "Content-Length: -0\r\n\r\n",
            "Content-Length: 0, 0\r\n\r\n",
            FormattableString.Invariant($"Transfer-Encoding: chunked\r\n\r\n{note.Length:x}\r\n{note}\r\n0\r\nX-Note: yes\r\n\r\n"),
            "Transfer-Encoding: chunked, chunked\r\n\r\n0\r\n\r\n",
            "Transfer-Encoding: gzip, chunked\r\n\r\n0\r\n\r\n",
            "Transfer-Encoding: chunked\r\n\r\n80000000\r\n",
            "Transfer-Encoding: chunked\r\n\r\nffffffffffffffff\r\n",
            "Transfer-Encoding: chunked\r\n\r\nxyz\r\n",
            "Trailer: X-Note\r\nContent-Length: 0\r\n\r\n",
        ];
        foreach (string framing in malformed)
        {
            await RefusedAsync(site, $"POST /echo HTTP/1.1\r\n{host}\r\nAuthorization: Bearer {site.Keys["ann"]}\r\nContent-Type: application/json\r\n{framing}", 400, cancellationToken);
        }

        await RefusedAsync(site, $"GET /hello HTTP/1.1\r\n{host}\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n", 400, cancellationToken);
        string padded = note + new string(' ', 9_990 - note.Length);
        foreach ((int length, int status) in ((int, int)[])[(9_990, 200), (10_001, 413)])
        {
            string many = string.Concat(padded.PadRight(length).Chunk(5).Select(static piece => FormattableString.Invariant($"{piece.Length:x}\r\n{new string(piece)}\r\n")));
            RawReply answer = await ExchangeAsync(site, $"POST /echo HTTP/1.1\r\n{host}\r\nAuthorization: Bearer {site.Keys["ann"]}\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\n{many}0\r\n\r\n", cancellationToken);
            Check.Equal(status, answer.Status, FormattableString.Invariant($"{length} bytes in small pieces"));
        }

        foreach (string pieces in (string[])[FormattableString.Invariant($"{note.Length:x}\r\n{note}\r\n0\r\n\r\n"), FormattableString.Invariant($"5\r\n{note[..5]}\r\n{note.Length - 5:x}\r\n{note[5..]}\r\n0\r\n\r\n")])
        {
            RawReply answer = await ExchangeAsync(site, $"POST /echo HTTP/1.1\r\n{host}\r\nAuthorization: Bearer {site.Keys["ann"]}\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\n{pieces}", cancellationToken);
            Check.Equal((200, note), (answer.Status, answer.Body));
        }

        foreach (string request in new[]
        {
            $"GET /hello HTTP/1.1\n{host}\r\n\r\n",
            $"GET /hello HTTP/1.1\r\n{host}\n\r\n",
            $"GET /hello HTTP/1.1\r\n{host}\r\n\n",
        })
        {
            await RefusedAsync(site, request, 400, cancellationToken, parser: true);
        }

        await CheckLogAsync(site, "Kestrel refused the request", 7, cancellationToken);
        await CheckLogAsync(site, "conflicting body lengths", 1, cancellationToken);
        await CheckLogAsync(site, "trailers", 2, cancellationToken);
        Check.True((await site.LogAsync("WEB-0300", cancellationToken)).All(static line => line.GetProperty("from").GetString() == "127.0.0.1"), "every refusal names the sender");
    }

    [Test]
    private static async Task Unread_body_closes_the_connection(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        string host = $"Host: localhost:{site.Port}\r\n";
        foreach ((string path, string header, int status) in new[]
        {
            ("/echo", "Expect: something-else\r\n", 400),
            ("/missing", "", 404),
        })
        {
            using RawConnection socket = await RawConnection.OpenAsync(site.Port, cancellationToken);
            await socket.SendAsync($"POST {path} HTTP/1.1\r\n{host}{header}Content-Length: 3\r\n\r\nabcGET /hello HTTP/1.1\r\n{host}\r\n", cancellationToken);
            RawReply reply = await socket.ReadAsync(cancellationToken);
            Check.Equal(status, reply.Status);
            Check.Equal("close", reply.Headers.GetValueOrDefault("Connection"));
            Check.Equal("", await socket.ReadRemainingAsync(cancellationToken));
        }
    }

    [Test]
    private static async Task Host_is_exact_and_single(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        foreach (string host in new[] { "localhost", "LOCALHOST", "127.0.0.1", "[::1]" })
        {
            Check.Equal(200, (await ExchangeAsync(site, Standard(site, host: $"{host}:{site.Port}"), cancellationToken)).Status);
        }

        foreach (string host in new[] { $"example.invalid:{site.Port}", $"localhost.example:{site.Port}", "localhost", $"localhost:0{site.Port}", $"localhost.:{site.Port}" })
        {
            await RefusedAsync(site, Standard(site, host: host), 421, cancellationToken);
        }

        await RefusedAsync(site, Standard(site, headers: $"Host: localhost:{site.Port}\r\n"), 400, cancellationToken, parser: true);
        await RefusedAsync(site, Standard(site, host: $"localhost:{site.Port},localhost:{site.Port}"), 400, cancellationToken, parser: true);
        await RefusedAsync(site, "GET /hello HTTP/1.1\r\n\r\n", 400, cancellationToken, parser: true);
        DefaultHttpContext context = RequestContext(site);
        context.Request.Headers.Host = default;
        Check.Equal("site name", RequestCheck.Judge(context, site.Port)?.Detail);
        context.Request.Headers.Host = new Microsoft.Extensions.Primitives.StringValues([$"localhost:{site.Port}", $"localhost:{site.Port}"]);
        Check.Equal("site name", RequestCheck.Judge(context, site.Port)?.Detail);
        context.Request.IsHttps = true;
        foreach ((string host, int? status) in new (string, int?)[] { ("localhost", null), ("LOCALHOST", null), ("127.0.0.1", 421), ("[::1]", 421) })
        {
            context.Request.Headers.Host = $"{host}:{site.Port}";
            Check.Equal(status, RequestCheck.Judge(context, site.Port)?.Status, host);
        }

        await CheckLogAsync(site, "site name", 5, cancellationToken);
        await CheckLogAsync(site, "Kestrel refused the request", 3, cancellationToken);
    }

    [Test]
    private static async Task Raw_address_is_checked_before_routing(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        string[] paths =
        [
            $"http://localhost:{site.Port}/hello", "*", "localhost:123", "/./hello", "/a/../hello", "/hello/.",
            "/hello/%2E%2e", "/%2e/hello", "/a/.%2E/hello", "//hello", "/hello//", "/a//hello", "/he%2flo",
            "/he%2Flo", "/he%5clo", "/he%5Clo", "/he\\lo", "/hello%", "/hello%0", "/hello%xy",
            "/helló", "/%C0%AF", "/%ED%A0%80", "/%F4%90%80%80", "/%C3", "/%C3/%A9",
            "/hello?bad=%", "/hello?bad=%xz", "/hello?bad=%0", "/hello#part",
        ];
        int parserRefusals = 0;
        foreach (string path in paths)
        {
            bool parserOnly = path is "*" or "localhost:123" or "/helló" or "/hello#part";
            parserRefusals += await RefusedAsync(site, Standard(site, path: path), path is "*" or "localhost:123" ? 405 : 400, cancellationToken, parser: parserOnly, label: path) ? 1 : 0;
        }

        DefaultHttpContext context = RequestContext(site);
        foreach (string target in new[] { "*", "localhost:123", "", "/he\u016Clo", "/he\\lo", "/hello#part", "/hello?bad=#part" })
        {
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
            Check.Equal("request target", RequestCheck.Judge(context, site.Port)?.Detail);
        }

        foreach (int value in Enumerable.Range(0, 32).Append(127))
        {
            string escape = FormattableString.Invariant($"%{value:x2}");
            parserRefusals += await RefusedAsync(site, Standard(site, path: $"/hello{escape}"), 400, cancellationToken, label: $"path {escape}") ? 1 : 0;
            if (value is 9 or 10 or 13)
            {
                Check.Equal(200, (await ExchangeAsync(site, Standard(site, path: $"/hello?note={escape}"), cancellationToken)).Status);
                continue;
            }

            parserRefusals += await RefusedAsync(site, Standard(site, path: $"/hello?hidden={escape}"), 400, cancellationToken, label: $"query {escape}") ? 1 : 0;
        }

        Check.Equal(200, (await ExchangeAsync(site, Standard(site, path: "/hello?next=%2Fone%5ctwo&literal=%25"), cancellationToken)).Status);
        Check.Equal(404, (await ExchangeAsync(site, Standard(site, path: "/caf%C3%A9"), cancellationToken)).Status);
        Check.Equal(404, (await ExchangeAsync(site, Standard(site, path: "/hello/"), cancellationToken)).Status);
        await CheckLogAsync(site, "Kestrel refused the request", parserRefusals, cancellationToken);
        IReadOnlyList<JsonElement> entries = await site.LogAsync(null, cancellationToken);
        Check.True(entries.All(static entry => !entry.GetRawText().Contains("hidden", StringComparison.Ordinal)), "The request query leaked into the security log.");
    }

    [Test]
    private static async Task Methods_and_packed_data_are_refused(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        int parserRefusals = 0;
        foreach (string method in new[] { "OPTIONS", "TRACE", "CONNECT", "BREW", "get" })
        {
            parserRefusals += await RefusedAsync(site, Standard(site, method: method), 400, cancellationToken, label: method) ? 1 : 0;
        }

        await CheckLogAsync(site, "Kestrel refused the request", parserRefusals, cancellationToken);
        foreach (string method in new[] { "GET", "HEAD" })
        {
            await RefusedAsync(site, Standard(site, method: method, headers: "Content-Length: 1\r\n", body: "x"), 400, cancellationToken, noBody: method == "HEAD");
        }

        foreach (string method in new[] { "HEAD", "PUT", "PATCH", "DELETE" })
        {
            Check.Equal(method == "HEAD" ? 200 : 405, (await ExchangeAsync(site, Standard(site, method: method), cancellationToken, noBody: method == "HEAD")).Status);
        }

        Check.Equal(200, (await ExchangeAsync(site, Standard(site, headers: "Content-Length: 0\r\n"), cancellationToken)).Status);
        foreach (string headers in new[] { "Content-Encoding: gzip\r\n", "Content-Encoding: identity\r\n", "Content-Type: application/zip\r\n" })
        {
            await RefusedAsync(site, Standard(site, method: "POST", path: "/echo", headers: headers + "Content-Length: 3\r\n", body: "abc"), 415, cancellationToken);
        }

        using RawConnection socket = await RawConnection.OpenAsync(site.Port, cancellationToken);
        await socket.SendAsync(Standard(site, method: "POST", path: "/echo", headers: $"Authorization: Bearer {site.Keys["ann"]}\r\nContent-Type: application/json\r\nExpect: 100-continue\r\nContent-Length: 23\r\n"), cancellationToken);
        Check.Equal(100, (await socket.ReadAsync(cancellationToken)).Status);
        await socket.SendAsync("""{"title":"a","count":3}""", cancellationToken);
        Check.Equal(200, (await socket.ReadAsync(cancellationToken)).Status);
    }

    [Test]
    private static async Task Protocol_and_request_head_limits_are_enforced(CancellationToken cancellationToken)
    {
        Settings settings = new() { AddressBytes = 512, HeaderBytes = 1024, HeaderCount = 16 };
        KestrelServerOptions options = new() { AddServerHeader = true, AllowSynchronousIO = true };
        RequestCheck.SetUp(options, settings);
        Check.Equal(settings.AddressBytes, options.Limits.MaxRequestLineSize);
        Check.Equal(settings.HeaderBytes, options.Limits.MaxRequestHeadersTotalSize);
        Check.Equal(settings.HeaderCount, options.Limits.MaxRequestHeaderCount);
        Check.Equal<long?>(0, options.Limits.MaxConcurrentUpgradedConnections);
        Check.True(!options.AllowSynchronousIO, "Synchronous request I/O was enabled.");
        Check.True(!options.AddServerHeader, "Kestrel was configured to identify itself.");
        options.Listen(IPAddress.Loopback, 0, listen => Check.Equal(HttpProtocols.Http1, listen.Protocols));

        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        using (RawConnection socket = await RawConnection.OpenAsync(site.Port, cancellationToken))
        {
            await socket.SendAsync("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n", cancellationToken);
            byte[] frame = await socket.ReadBytesToCloseAsync(cancellationToken);
            Check.True(frame.Length == 17 && frame.AsSpan(0, 9).SequenceEqual(new byte[] { 0, 0, 8, 7, 0, 0, 0, 0, 0 }),
                $"Expected a single GOAWAY frame, got {Convert.ToHexString(frame)}");
        }

        RawReply offer = await ExchangeAsync(site, Standard(site, headers: "Connection: Upgrade, HTTP2-Settings\r\nUpgrade: h2c\r\nHTTP2-Settings: AAMAAABkAAQAAP__\r\n"), cancellationToken);
        Check.Equal((200, """{"greeting":"hello"}"""), (offer.Status, offer.Body));
        await RefusedAsync(site, Standard(site, headers: "Connection: Upgrade\r\nUpgrade: h2c, websocket\r\n"), 400, cancellationToken);
        await RefusedAsync(site, Standard(site, headers: "Upgrade: websocket\r\n"), 400, cancellationToken);
        await RefusedAsync(site, Standard(site, headers: "Connection: upgrade\r\n"), 400, cancellationToken);
        await RefusedAsync(site, $"GET /hello HTTP/1.0\r\nHost: localhost:{site.Port}\r\n\r\n", 400, cancellationToken);
        await RefusedAsync(site, Standard(site, path: "/" + new string('a', new Settings().AddressBytes)), 414, cancellationToken, parser: true);
        await RefusedAsync(site, Standard(site, headers: $"X-Note: {new string('a', new Settings().HeaderBytes)}\r\n"), 431, cancellationToken, parser: true);
        await RefusedAsync(site, Standard(site, headers: string.Concat(Enumerable.Repeat("X-Note: a\r\n", new Settings().HeaderCount))), 431, cancellationToken, parser: true);
        await CheckLogAsync(site, "Kestrel refused the request", 4, cancellationToken);
    }

    [Test]
    private static async Task Single_headers_refuse_multiple_values(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        (string Name, string Value)[] headers =
        [
            ("Content-Type", "application/json"), ("Authorization", "Bearer example"),
            ("Origin", $"http://localhost:{site.Port}"), ("Transfer-Encoding", "chunked"),
        ];
        foreach ((string name, string value) in headers)
        {
            string rest = name == "Transfer-Encoding" ? "0\r\n\r\n" : "";
            await RefusedAsync(site, Standard(site, method: "POST", path: "/echo", headers: $"{name}: {value}\r\n{name}: {value}\r\n", body: rest), 400, cancellationToken);
            await RefusedAsync(site, Standard(site, method: "POST", path: "/echo", headers: $"{name}: {value}, {value}\r\n", body: rest), 400, cancellationToken);
        }

        await CheckLogAsync(site, "repeated header", 8, cancellationToken);
        Check.Equal(200, (await ExchangeAsync(site, Standard(site, headers: "Content-Type: text/plain; note=\"a,b\"\r\n"), cancellationToken)).Status);
    }

    [Test]
    private static async Task Browser_and_curl_requests_succeed_on_a_kept_connection(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        using RawConnection socket = await RawConnection.OpenAsync(site.Port, cancellationToken);
        for (int repeat = 0; repeat < 4; repeat++)
        {
            foreach (string headers in Clients.Headers)
            {
                await socket.SendAsync(Standard(site, headers: headers), cancellationToken);
                RawReply reply = await socket.ReadAsync(cancellationToken);
                Check.Equal(200, reply.Status);
                Check.Equal("""{"greeting":"hello"}""", reply.Body);
                Check.True(reply.Headers.ContainsKey("X-Request-Number"), "The response has no request number.");
                Check.True(!reply.Headers.ContainsKey("Server"), "Kestrel sent its Server header.");
            }
        }
    }

    private static DefaultHttpContext RequestContext(WebSite site)
    {
        DefaultHttpContext context = new();
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Method = "GET";
        context.Request.Headers.Host = $"localhost:{site.Port}";
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = "/hello";
        return context;
    }

    private static string Standard(WebSite site, string method = "GET", string path = "/hello", string? host = null, string headers = "", string body = "") =>
        $"{method} {path} HTTP/1.1\r\nHost: {host ?? $"localhost:{site.Port}"}\r\n{headers}\r\n{body}";

    private static async Task<RawReply> ExchangeAsync(WebSite site, string request, CancellationToken cancellationToken, bool noBody = false)
    {
        using RawConnection socket = await RawConnection.OpenAsync(site.Port, cancellationToken);
        await socket.SendAsync(request, cancellationToken);
        return await socket.ReadAsync(cancellationToken, noBody);
    }

    private static async Task<bool> RefusedAsync(WebSite site, string request, int status, CancellationToken cancellationToken, bool parser = false, bool noBody = false, string label = "request")
    {
        RawReply reply = await ExchangeAsync(site, request, cancellationToken, noBody);
        Check.True(reply.Status == status, $"{label} expected {status}, got {reply.Status}");
        Check.Equal("close", reply.Headers.GetValueOrDefault("Connection"));
        Check.True(!reply.Headers.ContainsKey("Server"), "Kestrel sent its Server header.");
        bool fromParser = !reply.Headers.TryGetValue("X-Request-Number", out string? number);
        if (parser)
        {
            Check.True(fromParser, "The request should have stopped at the parser.");
        }

        if (!fromParser && !noBody)
        {
            using JsonDocument failure = JsonDocument.Parse(reply.Body);
            Check.Equal(number, failure.RootElement.GetProperty("request").GetString());
        }

        return fromParser;
    }

    private static async Task CheckLogAsync(WebSite site, string detail, int count, CancellationToken cancellationToken)
    {
        int shown = Math.Min(count, 5);
        int actual = 0;
        for (int attempt = 0; attempt < 25; attempt++)
        {
            actual = (await site.LogAsync(null, cancellationToken)).Count(entry => entry.GetProperty("detail").GetString() == detail);
            if (actual >= shown)
            {
                break;
            }

            await Task.Delay(20, cancellationToken);
        }

        Check.True(actual == shown, $"Expected {shown} events for {detail}, got {actual}");
    }
}
