using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.TestRunner;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Tests.Server;

internal static class TimeTests
{
    [Test]
    private static async Task Time_limits_end_slow_requests_without_waiting(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        foreach (string address in new[] { "/wait", "/calc", "/bad-stop" })
        {
            Task<RawAnswer> slow = site.Get(address);
            await MemoryRequest.WaitUntil(() => site.Clock.Waiting == 1, cancellationToken).ConfigureAwait(false);
            var watch = Stopwatch.StartNew();
            site.Clock.Advance(TimeSpan.FromSeconds(1.1));
            RawAnswer answer = await slow.ConfigureAwait(false);
            cases.Is("K3", address, answer.Code == 503 && answer.Text.Contains("too-slow", StringComparison.Ordinal) && watch.ElapsedMilliseconds < 2500, answer.Code + " " + watch.ElapsedMilliseconds);
        }

        await SlowBodyAsync(site, cases, cancellationToken).ConfigureAwait(false);
        await FilesAsync(site, cases, cancellationToken).ConfigureAwait(false);
        site.Clock.NextMinute();
        int stoppedBefore = site.State.Stopped;
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, site.Port, cancellationToken).ConfigureAwait(false);
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(RawClient.Request("GET", "/wait")), cancellationToken).ConfigureAwait(false);
            await MemoryRequest.WaitUntil(() => site.Clock.Waiting == 1, cancellationToken).ConfigureAwait(false);
        }

        await MemoryRequest.WaitUntil(() => site.State.Stopped > stoppedBefore && site.Server.Layer.Running == 0, cancellationToken).ConfigureAwait(false);
        cases.Is("K3", "a closed browser stops the work", site.Log.Lines[^1].Contains("visitor left", StringComparison.Ordinal), site.Log.Lines[^1]);
        site.Clock.NextMinute();
        using var other = new HttpClient();
        await OpenedAsync(other, site, cancellationToken).ConfigureAwait(false);
        Task<RawAnswer[]> load = Task.WhenAll(Enumerable.Range(0, 200).Select(_ => site.Raw(RawClient.Request("GET", "/keeper"), 20_000, cancellationToken)));
        var times = new List<double>();
        while (!load.IsCompleted && times.Count < 100)
        {
            var watch = Stopwatch.StartNew();
            await OpenedAsync(other, site, cancellationToken).ConfigureAwait(false);
            times.Add(watch.Elapsed.TotalMilliseconds);
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
        }

        RawAnswer[] done = await load.ConfigureAwait(false);
        cases.Is("K4", "others stay fast", times.Max() < 50 && done.All(static answer => answer.Code == 200) && site.State.KeeperTotal == 200, times.Max().ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms, " + done.Count(static answer => answer.Code == 200));
        await site.State.Keeper.WaitAsync(cancellationToken).ConfigureAwait(false);
        Task<RawAnswer> queued = site.Get("/keeper-1s");
        await MemoryRequest.WaitUntil(() => site.Clock.Waiting == 1, cancellationToken).ConfigureAwait(false);
        site.Clock.Advance(TimeSpan.FromSeconds(1.1));
        RawAnswer late = await queued.ConfigureAwait(false);
        site.State.Keeper.Release();
        cases.Is("K5", "time over in the queue", late.Code == 503, late);
        RawAnswer after = await site.Get("/keeper-1s").ConfigureAwait(false);
        cases.Is("K5", "the place is freed", after.Code == 200, after);
        bool cut = false;
        using (var client = new HttpClient())
        {
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + site.Port + "/half");
                message.Headers.Host = RawClient.Site;
                using HttpResponseMessage answer = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                await answer.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                cut = true;
            }
        }

        cases.Is("K6", "a failure after the answer started cuts the connection", cut);
        await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 0 && site.Clock.Waiting == 0, cancellationToken).ConfigureAwait(false);
        cases.Is("K6", "nothing is left running", site.Server.Layer.Holding == 0, site.Server.Layer.Holding);
        cases.Done();
    }

    private static async Task OpenedAsync(HttpClient client, ShopSite site, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + site.Port + "/items");
        message.Headers.Host = RawClient.Site;
        using HttpResponseMessage answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        Check.Equal(200, (int)answer.StatusCode);
    }

    private static async Task SlowBodyAsync(ShopSite site, CaseList cases, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, site.Port, cancellationToken).ConfigureAwait(false);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("POST /upload-1s HTTP/1.1\r\nHost: shop.example.com\r\nContent-Type: image/png\r\nContent-Length: 6000\r\n\r\nabc"), cancellationToken).ConfigureAwait(false);
        await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 1, cancellationToken).ConfigureAwait(false);
        await MemoryRequest.WaitUntil(() => site.Clock.Waiting == 1, 1000, cancellationToken).ConfigureAwait(false);
        site.Clock.Advance(TimeSpan.FromSeconds(1.1));
        bool ended = await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 0, 2000, cancellationToken).ConfigureAwait(false);
        string answer = string.Empty;
        if (ended)
        {
            byte[] buffer = new byte[4096];
            answer = Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
        }

        cases.Is("K7", "the time limit covers the body", answer.StartsWith("HTTP/1.1 503", StringComparison.Ordinal) && answer.Contains("too-slow", StringComparison.Ordinal), ended + " " + answer);
    }

    private static async Task FilesAsync(ShopSite site, CaseList cases, CancellationToken cancellationToken)
    {
        foreach ((string what, double secondsEachPart, bool whole) in new[] { ("a slow but honest line gets the whole file", 1.0, true), ("a trickle ends at the total", 25.0, false), ("a line that stands still ends", 31.0, false) })
        {
            using var slow = new SlowStream(site.Clock, TimeSpan.FromSeconds(secondsEachPart));
            HttpContext context = MemoryRequest.Make("GET", "/app/film.bin");
            context.Response.Body = slow;
            DateTimeOffset began = site.Clock.GetUtcNow();
            await site.Server.HandleAsync(context).ConfigureAwait(false);
            string line = site.Log.Lines[^1];
            bool right = whole
                ? slow.Length == ShopSite.FilmSize && site.Clock.GetUtcNow() - began > TimeSpan.FromMinutes(20)
                : slow.Length < ShopSite.FilmSize && line.Contains("too-slow", StringComparison.Ordinal);
            cases.Is("K8", what, right, slow.Length + " " + line);
        }

        foreach (string address in new[] { "/app/film.bin", "/big", "/deaf" })
        {
            site.Log.Clear();
            using var client = new TcpClient { ReceiveBufferSize = 4096 };
            await client.ConnectAsync(IPAddress.Loopback, site.Port, cancellationToken).ConfigureAwait(false);
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(RawClient.Request("GET", address)), cancellationToken).ConfigureAwait(false);
            await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 1, cancellationToken).ConfigureAwait(false);
            bool freed = false;
            for (int at = 0; at < 40 && !freed; at++)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                site.Clock.Advance(TimeSpan.FromSeconds(31));
                freed = await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 0, 50, cancellationToken).ConfigureAwait(false);
            }

            cases.Is("K8", address + " to a reader that stops reading frees its place", freed, site.Server.Layer.Running);
            await MemoryRequest.WaitUntil(() => site.Log.Lines.Count > 0, 1000, cancellationToken).ConfigureAwait(false);
            cases.Is("K8", address + " is logged as too slow", site.Log.Lines is [string only] && only.Contains("too-slow", StringComparison.Ordinal), string.Join("\n", site.Log.Lines));
        }

        await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 0, cancellationToken).ConfigureAwait(false);
    }
}
