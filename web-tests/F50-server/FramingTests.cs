using System.Text;
using Agni.TestRunner;

namespace Agni.Web.Tests.Server;

internal static class FramingTests
{
    private const string Fine = "{\"item_id\":1,\"quantity\":2,\"deliver_on\":\"2027-03-01\"}";

    [Test]
    private static async Task Unclear_framing_is_refused_and_the_connection_closed(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        RawAnswer pair = await site.Raw(Post("Content-Length: " + Fine.Length + "\r\n", Fine) + RawClient.Second, 1500, cancellationToken).ConfigureAwait(false);
        cases.Is("R0", "a normal pair on one connection", pair.Codes is [201, 200], string.Join(",", pair.Codes));
        var refused = new List<(string Id, string What, string Text)>
        {
            ("R1", "lone line feeds", "GET / HTTP/1.1\nHost: shop.example.com\n\n" + RawClient.Second),
            ("R2", "length and chunked", Post("Content-Length: 4\r\nTransfer-Encoding: chunked\r\n", "0\r\n\r\n") + RawClient.Second),
            ("R2", "chunked and length", Post("Transfer-Encoding: chunked\r\nContent-Length: 4\r\n", "0\r\n\r\n") + RawClient.Second),
        };
        refused.Add(("R9", "chunked in HTTP/1.0", Post("Connection: keep-alive\r\nTransfer-Encoding: chunked\r\n", Fine.Length.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + "\r\n" + Fine + "\r\n0\r\n\r\n").Replace("HTTP/1.1", "HTTP/1.0", StringComparison.Ordinal) + RawClient.Second));
        foreach (string header in new[] { "Content-Length: 2\r\nContent-Length: 3\r\n", "Content-Length: 2\r\nContent-Length: 2\r\n", "Content-Length: 2, 2\r\n", "Content-Length: +2\r\n", "Content-Length: -2\r\n", "Content-Length: 0x2\r\n" })
        {
            refused.Add(("R3", header.Trim(), Post(header, "{}") + RawClient.Second));
        }

        foreach (string chunks in new[] { "2;\nxx\r\n{}\r\n0\r\n\r\n", "2;a\rb\r\n{}\r\n0\r\n\r\n", "FFFFFFFFFFFFFFFFF\r\n{}\r\n0\r\n\r\n", "2\r\n{}xx0\r\n\r\n", "-2\r\n{}\r\n0\r\n\r\n", "0x2\r\n{}\r\n0\r\n\r\n" })
        {
            refused.Add(("R4", chunks.Replace("\r\n", "~", StringComparison.Ordinal), Post("Transfer-Encoding: chunked\r\n", chunks) + RawClient.Second));
        }

        foreach (string header in new[] { "Transfer-Encoding: xchunked\r\n", "Transfer-Encoding: chunked, chunked\r\n", "Transfer-Encoding: identity\r\n", "Transfer-Encoding : chunked\r\n", "Transfer-Encoding:\u000bchunked\r\n" })
        {
            refused.Add(("R6", header.Trim(), Post(header, "0\r\n\r\n") + RawClient.Second));
        }

        foreach ((string id, string what, string text) in refused)
        {
            RawAnswer answer = await site.Raw(text, 1500, cancellationToken).ConfigureAwait(false);
            cases.Is(id, what, answer.Codes is [400] && answer.Closed && !answer.Text.Contains("SECOND", StringComparison.Ordinal), string.Join(",", answer.Codes) + " closed " + answer.Closed);
        }

        cases.Done();
    }

    [Test]
    private static async Task Methods_cannot_be_switched_and_http2_is_checked_too(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        RawAnswer answer = await site.Post("/items/5", "{}", "X-HTTP-Method-Override: GET\r\n").ConfigureAwait(false);
        cases.Is("R7", "override header", answer.Code == 405, answer);
        answer = await site.Get("/items/5", "X-HTTP-Method: DELETE\r\n").ConfigureAwait(false);
        cases.Is("R7", "override on get", answer.Code == 200, answer);
        foreach (string method in new[] { "TRACE", "PROPFIND", "get", "PATCH", "CONNECT" })
        {
            answer = await site.Raw(RawClient.Request(method, "/items/5"), 3000, cancellationToken).ConfigureAwait(false);
            cases.Is("R8", method, answer.Code is 400 or 405 or 501, answer);
        }

        Dictionary<int, string> seen = await Http2Async(site.Http2Port, cancellationToken).ConfigureAwait(false);
        bool right = seen.GetValueOrDefault(1) == "200" && seen.GetValueOrDefault(3) is "reset" or "other" && seen.GetValueOrDefault(5) != "200"
            && seen.GetValueOrDefault(7) != "200" && (seen.GetValueOrDefault(9) == "200" || seen.ContainsKey(-1));
        cases.Is("R5", "http2", right, string.Join(" ", seen));
        cases.Done();
    }

    private static string Post(string headers, string body) =>
        "POST /orders HTTP/1.1\r\nHost: shop.example.com\r\nContent-Type: application/json\r\n" + headers + "\r\n" + body;

    private static async Task<Dictionary<int, string>> Http2Async(int port, CancellationToken cancellationToken)
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
        System.Net.Sockets.NetworkStream stream = client.GetStream();
        byte[] start = [.. Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"), .. Frame(4, 0, 0, []), .. Frame(1, 5, 1, Headers(Get("/items")))];
        await stream.WriteAsync(start, cancellationToken).ConfigureAwait(false);
        byte[] post = [.. Frame(1, 4, 3, Headers([.. Get("/orders", "POST"), ("content-type", "application/json"), ("content-length", "50")])), .. Frame(0, 1, 3, "{}"u8.ToArray())];
        await stream.WriteAsync(post, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(Frame(1, 5, 5, Headers([.. Get("/items"), ("x-a", "1\r\nx-b: 2")])), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(Frame(1, 5, 7, Headers([.. Get("/items"), ("transfer-encoding", "chunked")])), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(Frame(1, 5, 9, Headers(Get("/items"))), cancellationToken).ConfigureAwait(false);
        var seen = new Dictionary<int, string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(3000);
        try
        {
            while (!(seen.ContainsKey(9) && seen.ContainsKey(7)))
            {
                byte[] head = new byte[9];
                await stream.ReadExactlyAsync(head, stop.Token).ConfigureAwait(false);
                byte[] payload = new byte[(head[0] << 16) | (head[1] << 8) | head[2]];
                await stream.ReadExactlyAsync(payload, stop.Token).ConfigureAwait(false);
                int id = ((head[5] & 127) << 24) | (head[6] << 16) | (head[7] << 8) | head[8];
                if (head[3] == 1)
                {
                    seen.TryAdd(id, payload.Length > 0 && payload.Contains((byte)0x88) ? "200" : "other");
                }
                else if (head[3] == 3)
                {
                    seen[id] = "reset";
                }
                else if (head[3] == 7)
                {
                    seen[-1] = "goaway";
                    break;
                }
            }
        }
        catch (Exception problem) when (problem is OperationCanceledException or IOException or EndOfStreamException)
        {
        }

        return seen;
    }

    private static (string, string)[] Get(string path, string method = "GET") =>
        [(":method", method), (":scheme", "http"), (":path", path), (":authority", RawClient.Site)];

    private static byte[] Frame(byte type, byte flags, int stream, byte[] payload) =>
        [(byte)(payload.Length >> 16), (byte)(payload.Length >> 8), (byte)payload.Length, type, flags, (byte)(stream >> 24), (byte)(stream >> 16), (byte)(stream >> 8), (byte)stream, .. payload];

    private static byte[] Headers(params (string Name, string Value)[] headers)
    {
        var bytes = new List<byte>();
        foreach ((string name, string value) in headers)
        {
            bytes.Add(0);
            bytes.Add((byte)name.Length);
            bytes.AddRange(Encoding.Latin1.GetBytes(name));
            bytes.Add((byte)value.Length);
            bytes.AddRange(Encoding.Latin1.GetBytes(value));
        }

        return [.. bytes];
    }
}
