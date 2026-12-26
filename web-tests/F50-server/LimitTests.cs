using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.TestRunner;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Tests.Server;

internal static class LimitTests
{
    [Test]
    private static async Task Bodies_have_size_and_depth_limits(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        foreach ((string address, int size, int status) in new[] { ("/upload", 1_048_576, 200), ("/upload", 1_048_577, 413), ("/upload-big", 3_000_000, 200), ("/upload-big", 3_000_001, 413) })
        {
            string id = address == "/upload" ? "L1" : "L2";
            string body = new('x', size);
            RawAnswer answer = await site.Raw(RawClient.Request("POST", address, body: body, type: "image/png"), 8000, cancellationToken).ConfigureAwait(false);
            cases.Is(id, address + " " + size, answer.Code == status && (status != 200 || answer.Body == size.ToString(System.Globalization.CultureInfo.InvariantCulture)), answer);
            string chunked = "POST " + address + " HTTP/1.1\r\nHost: shop.example.com\r\nConnection: close\r\nContent-Type: image/png\r\nTransfer-Encoding: chunked\r\n\r\n"
                + size.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + "\r\n" + body + "\r\n0\r\n\r\n";
            answer = await site.Raw(chunked, 8000, cancellationToken).ConfigureAwait(false);
            cases.Is(id, address + " " + size + " without a length", answer.Code == status, answer);
        }

        foreach ((int items, int status) in new[] { (1000, 200), (1001, 400) })
        {
            RawAnswer answer = await site.Post("/lines", "{\"lines\":[" + string.Join(',', Enumerable.Repeat("1", items)) + "]}").ConfigureAwait(false);
            cases.Is("L4", items + " items", answer.Code == status, answer);
        }

        foreach ((int levels, string has) in new[] { (32, "must be"), (33, "not-json") })
        {
            RawAnswer answer = await site.Post("/deep", new string('[', levels) + new string(']', levels)).ConfigureAwait(false);
            cases.Is("L4", levels + " levels", answer.Code == 400 && answer.Text.Contains(has, StringComparison.Ordinal), answer);
        }

        cases.Done();
    }

    [Test]
    private static async Task Slow_clients_are_cut(CancellationToken cancellationToken)
    {
        var choices = new SiteChoices(HeadersTimeout: TimeSpan.FromSeconds(2), SlowDataGrace: TimeSpan.FromSeconds(2), SlowestAnswerBytesPerSecond: 1_000_000);
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken, choices).ConfigureAwait(false);
        Task<RawAnswer> headers = site.Raw("GET / HTTP/1.1\r\nHost: shop.example.com\r\n", 9000, cancellationToken);
        Task<RawAnswer> body = site.Raw("POST /orders HTTP/1.1\r\nHost: shop.example.com\r\nContent-Type: application/json\r\nContent-Length: 1000\r\n\r\n{", 9000, cancellationToken);
        Task<long> reader = SlowReaderAsync(site.Port, cancellationToken);
        var cases = new CaseList();
        RawAnswer slowHeaders = await headers.ConfigureAwait(false);
        cases.Is("L5", "slow headers", slowHeaders.Closed && slowHeaders.Milliseconds < 8000, slowHeaders.Milliseconds);
        RawAnswer slowBody = await body.ConfigureAwait(false);
        cases.Is("L5", "slow body", slowBody.Closed && slowBody.Milliseconds < 8000, slowBody.Milliseconds);
        long read = await reader.ConfigureAwait(false);
        cases.Is("L5", "slow reader", read < 90_000_000, read);
        cases.Done();
    }

    [Test]
    private static async Task Too_many_requests_are_refused(CancellationToken cancellationToken)
    {
        var cases = new CaseList();
        await using (ShopSite busy = await ShopSite.StartShopAsync(cancellationToken, new SiteChoices(AtOnce: 20, PerVisitor: 20)).ConfigureAwait(false))
        {
            Task<RawAnswer>[] held = [.. Enumerable.Range(0, 20).Select(_ => busy.Get("/hold"))];
            await MemoryRequest.WaitUntil(() => busy.Server.Layer.Running == 20, cancellationToken).ConfigureAwait(false);
            RawAnswer extra = await busy.Get("/items").ConfigureAwait(false);
            cases.Is("L6", "one too many", extra.Code == 503 && extra.Text.Contains("Retry-After: 1", StringComparison.Ordinal), extra);
            busy.State.Hold.TrySetResult();
            RawAnswer[] all = await Task.WhenAll(held).ConfigureAwait(false);
            cases.Is("L6", "the others go on", all.All(static answer => answer.Code == 200), string.Join(",", all.Select(static answer => answer.Code)));
        }

        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken, new SiteChoices(PerVisitor: 50)).ConfigureAwait(false))
        {
            Task<RawAnswer>[] held = [.. Enumerable.Range(0, 50).Select(_ => site.Get("/hold"))];
            await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 50, cancellationToken).ConfigureAwait(false);
            RawAnswer extra = await site.Get("/items").ConfigureAwait(false);
            cases.Is("L10", "51 at once from one visitor", extra.Code == 429 && extra.Text.Contains("at once", StringComparison.Ordinal), extra);
            var wide = new List<Task>();
            var contexts = new List<HttpContext>();
            for (int at = 0; at < 50; at++)
            {
                HttpContext context = MemoryRequest.Make("GET", "/hold", IPAddress.Parse("2001:db8:1:" + at.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + "::1"), https: true);
                contexts.Add(context);
                wide.Add(site.Server.HandleAsync(context));
            }

            await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 100, cancellationToken).ConfigureAwait(false);
            HttpContext sameBlock = MemoryRequest.Make("GET", "/items", IPAddress.Parse("2001:db8:1:ff::9"), https: true);
            await site.Server.HandleAsync(sameBlock).ConfigureAwait(false);
            cases.Is("L9", "IPv6 counts by /48", sameBlock.Response.StatusCode == 429, sameBlock.Response.StatusCode);
            HttpContext otherBlock = MemoryRequest.Make("GET", "/items", IPAddress.Parse("2001:db8:2::9"), https: true);
            await site.Server.HandleAsync(otherBlock).ConfigureAwait(false);
            cases.Is("L9", "another /48", otherBlock.Response.StatusCode == 200, otherBlock.Response.StatusCode);
            site.State.Hold.TrySetResult();
            await Task.WhenAll(wide).ConfigureAwait(false);
            RawAnswer[] all = await Task.WhenAll(held).ConfigureAwait(false);
            cases.Is("L10", "the held ones finish", all.All(static answer => answer.Code == 200) && contexts.All(static context => context.Response.StatusCode == 200), string.Join(",", all.Select(static answer => answer.Code)));
            await MemoryRequest.WaitUntil(() => site.Server.Layer.Holding == 0, cancellationToken).ConfigureAwait(false);
            cases.Is("L8", "the holding table empties", site.Server.Layer.Holding == 0, site.Server.Layer.Holding);
        }

        var keys = new HeldKeys();
        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken, new SiteChoices(PerVisitor: 2, Who: keys)).ConfigureAwait(false))
        {
            static HttpContext Guess(string from) => MemoryRequest.Make("GET", "/items", IPAddress.Parse(from), https: true, headers: ("Authorization", "Bearer x"));
            Task[] looking = [.. Enumerable.Range(0, 2).Select(_ => site.Server.HandleAsync(Guess("192.0.2.1")))];
            HttpContext third = Guess("192.0.2.1");
            Task refused = site.Server.HandleAsync(third);
            Task elsewhere = site.Server.HandleAsync(Guess("192.0.2.2"));
            await MemoryRequest.WaitUntil(() => keys.Asked >= 3, cancellationToken).ConfigureAwait(false);
            cases.Is("L10", "a third key from one visitor is not looked up", keys.Asked == 3 && refused.IsCompleted && third.Response.StatusCode == 429, keys.Asked + " " + third.Response.StatusCode);
            keys.Answer.SetResult();
            await Task.WhenAll([.. looking, refused, elsewhere]).ConfigureAwait(false);
            cases.Is("L8", "the looked-up keys are let go", site.Server.Layer.Holding == 0, site.Server.Layer.Holding);
        }

        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false))
        {
            string ann = site.SignIn("ann");
            using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + site.Port) };
            int[] byAddress = await ManyAsync(client, null, 301, cancellationToken).ConfigureAwait(false);
            cases.Is("L7", "by address", byAddress[299] == 200 && byAddress[300] == 429, byAddress.Count(static code => code == 200));
            int[] byLogin = await ManyAsync(client, ann, 301, cancellationToken).ConfigureAwait(false);
            cases.Is("L7", "by login", byLogin[299] == 200 && byLogin[300] == 429, byLogin.Count(static code => code == 200));
            site.Clock.NextMinute();
            int[] later = await ManyAsync(client, null, 1, cancellationToken).ConfigureAwait(false);
            cases.Is("L7", "the next minute", later[0] == 200, later[0]);
            site.Clock.NextMinute();
            foreach (string address in new[] { "2001:db8:1:2::1", "198.51.100.7" })
            {
                HttpContext context = new DefaultHttpContext();
                for (int at = 0; at < 57; at++)
                {
                    context = MemoryRequest.Make(at < 50 ? "GET" : "POST", at < 50 ? "/items" : "/sign-in", IPAddress.Parse(address), https: true);
                    await site.Server.HandleAsync(context).ConfigureAwait(false);
                    cases.Is("L11", address + " request " + at, context.Response.StatusCode == (at < 55 ? 200 : 429), context.Response.StatusCode);
                }
            }

            foreach ((string address, int times, int status) in new[] { ("2001:db8:7:1::1", 3100, 429), ("2001:db8:7:2::1", 1, 200) })
            {
                HttpContext context = new DefaultHttpContext();
                for (int at = 0; at < times; at++)
                {
                    context = MemoryRequest.Make("GET", "/items", IPAddress.Parse(address), https: true);
                    await site.Server.HandleAsync(context).ConfigureAwait(false);
                }

                cases.Is("L11", address + " does not use up its neighbours' count", context.Response.StatusCode == status, context.Response.StatusCode);
            }
        }

        var clock = new ManualClock();
        var counter = new MinuteCounter(100_000, clock);
        for (int at = 0; at < 1_000_000; at++)
        {
            counter.Take("a" + at, 300, out _);
        }

        cases.Is("L8", "the minute table stays bounded", counter.Size <= 100_001, counter.Size);
        cases.Is("L9", "IPv6 /64 per minute", VisitorAddress.Network64(IPAddress.Parse("2001:db8:1:2::1")) == VisitorAddress.Network64(IPAddress.Parse("2001:db8:1:2:ffff::9"))
            && VisitorAddress.Network64(IPAddress.Parse("2001:db8:1:3::1")) != VisitorAddress.Network64(IPAddress.Parse("2001:db8:1:2::1")));
        cases.Done();
    }

    private static async Task<int[]> ManyAsync(HttpClient client, string? cookie, int count, CancellationToken cancellationToken)
    {
        var codes = new List<int>();
        string? wait = null;
        for (int at = 0; at < count; at++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "/items");
            message.Headers.Host = RawClient.Site;
            if (cookie is not null)
            {
                message.Headers.Add("Cookie", "__Host-session=" + cookie);
            }

            using HttpResponseMessage answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            codes.Add((int)answer.StatusCode);
            if (codes[^1] == 429)
            {
                wait = answer.Headers.RetryAfter?.ToString();
            }
        }

        if (codes[^1] == 429 && wait is null)
        {
            codes[^1] = 0;
        }

        return [.. codes];
    }

    private static async Task<long> SlowReaderAsync(int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient { ReceiveBufferSize = 4096 };
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(RawClient.Request("GET", "/big")), cancellationToken).ConfigureAwait(false);
        await Task.Delay(5000, cancellationToken).ConfigureAwait(false);
        long read = 0;
        byte[] buffer = new byte[1 << 16];
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stop.CancelAfter(5000);
            int count;
            while ((count = await client.GetStream().ReadAsync(buffer, stop.Token).ConfigureAwait(false)) > 0)
            {
                read += count;
            }
        }
        catch (Exception problem) when (problem is IOException or OperationCanceledException)
        {
        }

        return read;
    }
}
