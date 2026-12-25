using System.Text;
using System.Text.RegularExpressions;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Web.Tests.Groundwork;

namespace Agni.Web.Tests.Server;

internal static partial class ErrorTests
{
    [Test]
    private static async Task Failures_show_a_number_and_keep_the_reason_in_the_log(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        var bodies = new StringBuilder();
        foreach ((string what, int status, string shown) in new[] { ("none", 404, "There is no such item"), ("sold", 409, "Not enough"), ("db", 500, "could not save"), ("call", 502, "exchange rate"), ("file", 400, "photo") })
        {
            RawAnswer answer = await site.Get("/fail/" + what).ConfigureAwait(false);
            bodies.Append(answer.Text);
            bool right = answer.Code == status && answer.Text.Contains(shown, StringComparison.Ordinal) && answer.Text.Contains("application/problem+json", StringComparison.Ordinal);
            cases.Is(what is "none" or "sold" ? "E1" : "E2", what, right, answer);
        }

        foreach (string what in new[] { "divide", "list", "dotnet" })
        {
            RawAnswer answer = await site.Get("/fail/" + what).ConfigureAwait(false);
            bodies.Append(answer.Text);
            cases.Is("E2", what, answer.Code == 500 && answer.Text.Contains("\"number\":\"", StringComparison.Ordinal), answer);
        }

        cases.Is("E2", "details only in the log", site.Log.Lines.Any(static line => line.Contains("secret_table", StringComparison.Ordinal)), site.Log.Lines.Count);
        cases.Is("E4", "nothing internal in an answer", !Internal().IsMatch(bodies.ToString()), bodies.ToString());
        RawAnswer outside = await site.Get("/outside").ConfigureAwait(false);
        cases.Is("H6", "a redirect leaving the site", outside.Code == 500 && !outside.Text.Contains("Location", StringComparison.Ordinal), outside);
        cases.Done();
    }

    [Test]
    private static async Task A_stop_in_agni_code_ends_only_its_own_request(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.CompileHandlers("web", Sample.Read("failing"), ["fail"], cancellationToken).ConfigureAwait(false);
        object stock = code.Call("make")!;
        RouteInput[] inputs = [ShopRoutes.Path("what", new(ValueKind.Text, 0, 20)), ShopRoutes.Query("zero", new(ValueKind.WholeNumber, 0, 0))];
        var anyone = new AccessRule(Public: true);
        WebRoute[] routes =
        [
            new(0, "GET", "/fail/{what}?zero={zero}", anyone, inputs),
            new(1, "GET", "/spoil", anyone),
            new(2, "GET", "/count", anyone),
        ];
        async Task Answer(long route, WebCall call)
        {
            switch (route)
            {
                case 0:
                    await code.CallAsync("Answer", route, call).ConfigureAwait(false);
                    break;
                case 1:
                    code.Call("spoil", stock, 0L);
                    call.Give("never");
                    break;
                default:
                    call.Give(code.Call("count", stock));
                    break;
            }
        }

        await using ShopSite site = await ShopSite.StartAsync(routes, Answer, cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        RawAnswer fine = await site.Get("/fail/none?zero=0").ConfigureAwait(false);
        cases.Is("K1", "generated code answers", fine.Code == 200 && fine.Body == "fine 0", fine);
        var bodies = new StringBuilder();
        foreach (string what in new[] { "divide", "overflow", "list", "promise", "deep", "spoil" })
        {
            site.Clock.NextMinute();
            string address = what == "spoil" ? "/spoil" : "/fail/" + what + "?zero=0";
            RawAnswer[] answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(at => site.Get(at == 20 ? address : "/count"))).ConfigureAwait(false);
            bodies.Append(answers[20].Text);
            string number = Number().Match(answers[20].Text).Groups[1].Value;
            bool logged = number.Length > 0 && site.Log.Lines.Any(line => line.Contains(number, StringComparison.Ordinal) && line.Contains("web.agni", StringComparison.Ordinal));
            bool others = answers.Where(static (_, at) => at != 20).All(static answer => answer.Code == 200 && answer.Body == "3");
            cases.Is("K1", what, answers[20].Code == 500 && answers[20].Text.Contains("application/problem+json", StringComparison.Ordinal) && others, answers[20]);
            cases.Is("E3", what + " has its number in the log", logged, number);
        }

        cases.Is("K2", "the keeper is put back", (long)code.Call("count", stock)! == 3L);
        cases.Is("E4", "nothing internal in an answer", !Internal().IsMatch(bodies.ToString()), bodies.ToString());
        cases.Done();
    }

    [Test]
    private static async Task The_log_has_one_safe_line_per_request(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        await site.Get("/find?n=1&word=%0a%7b%22status%22:1%7d%e2%80%a8").ConfigureAwait(false);
        await site.Get("/items", "User-Agent: a\u0085b\r\n").ConfigureAwait(false);
        await site.Get("/nothing%c2%85here").ConfigureAwait(false);
        await site.Get("/fail/db").ConfigureAwait(false);
        IReadOnlyList<string> lines = site.Log.Lines;
        bool safe = lines.All(static line => !line.Any(char.IsControl) && !line.Contains('\u2028', StringComparison.Ordinal) && !line.Contains('\u0085', StringComparison.Ordinal)
            && !line.Contains("word", StringComparison.Ordinal) && !line.Contains("status\\\":1", StringComparison.Ordinal));
        bool each = lines.Any(static line => line.Contains("\"route\":\"GET /find\"", StringComparison.Ordinal)) && lines.Any(static line => line.Contains("bad-address", StringComparison.Ordinal))
            && lines.Any(static line => line.Contains("storage-failed", StringComparison.Ordinal));
        cases.Is("E5", "one safe line each", safe && each && lines.All(static line => line.StartsWith('{') && line.EndsWith('}')), string.Join("\n", lines));
        site.Log.Clear();
        await site.Get("/items/%00?word=geheim").ConfigureAwait(false);
        await site.Raw("GET /items?word=geheim HTTP/9.9\r\nHost: shop.example.com\r\n\r\n", 1500, cancellationToken).ConfigureAwait(false);
        await MemoryRequest.WaitUntil(() => site.Log.Lines.Count >= 2, 2000, cancellationToken).ConfigureAwait(false);
        lines = site.Log.Lines;
        bool refusals = lines.Count == 2 && lines[0].Contains("\"status\":400", StringComparison.Ordinal) && lines[1].Contains("\"status\":505", StringComparison.Ordinal)
            && lines.All(static line => line.Contains("unreadable", StringComparison.Ordinal) && !line.Contains("geheim", StringComparison.Ordinal));
        cases.Is("E9", "what Kestrel refuses is logged without the address", refusals, string.Join("\n", lines));
        foreach ((string what, string text, string kind) in new[]
        {
            ("an odd transfer coding", "GET /items HTTP/1.1\r\nHost: shop.example.com\r\nTransfer-Encoding: geheim\r\n\r\n", "unreadable"),
            ("a broken chunk", "POST /orders HTTP/1.1\r\nHost: shop.example.com\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\ngeheim\r\n", "bad-request"),
            ("a broken chunk nobody read", "POST /nowhere HTTP/1.1\r\nHost: shop.example.com\r\nTransfer-Encoding: chunked\r\n\r\ngeheim\r\n", "not-found"),
            ("a long body nobody read", "POST /nowhere HTTP/1.1\r\nHost: shop.example.com\r\nContent-Length: 200000000\r\n\r\ngeheim", "not-found"),
        })
        {
            site.Log.Clear();
            await site.Raw(text, 1500, cancellationToken).ConfigureAwait(false);
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            cases.Is("E9", what + " has one line without the visitor's text", site.Log.Lines is [string only] && only.Contains(kind, StringComparison.Ordinal) && !only.Contains("geheim", StringComparison.Ordinal), string.Join("\n", site.Log.Lines));
        }

        site.Log.Clear();
        await site.Raw("GET /items HTTP/1.1\r\nHost: shop.example.com\r\n\r\ngeheim\r\n\r\n", 1500, cancellationToken).ConfigureAwait(false);
        await MemoryRequest.WaitUntil(() => site.Log.Lines.Count >= 2, 1000, cancellationToken).ConfigureAwait(false);
        cases.Is("E9", "an unreadable second request has its own line", site.Log.Lines is [_, string next] && next.Contains("unreadable", StringComparison.Ordinal), string.Join("\n", site.Log.Lines));
        await site.Post("/form", "email=ann%40private.de&message=geheim", type: "application/x-www-form-urlencoded").ConfigureAwait(false);
        await site.Post("/form", "email=ann%40private.de&message=", type: "application/x-www-form-urlencoded").ConfigureAwait(false);
        cases.Is("E6", "no personal data", site.Log.Lines.All(static line => !line.Contains("private.de", StringComparison.Ordinal) && !line.Contains("geheim", StringComparison.Ordinal)), string.Join("\n", site.Log.Lines));
        foreach ((string address, int refused) in new[] { ("/me", 1), ("/items", 0) })
        {
            site.Log.Clear();
            await site.Get(address).ConfigureAwait(false);
            int count = site.Log.Lines.Count(static line => line.Contains("\"kind\":\"refused\"", StringComparison.Ordinal));
            cases.Is("E7", address, count == refused && site.Log.Lines.Count == 1, string.Join("\n", site.Log.Lines));
        }

        site.Log.Broken = true;
        RawAnswer unlogged = await site.Raw(RawClient.Request("OPTIONS", "/items"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("E10", "a broken log does not change the answer", unlogged.Code == 204 && unlogged.Text.Contains("nosniff", StringComparison.Ordinal), unlogged);
        site.Log.Broken = false;
        site.Log.Clear();
        await site.Get("/items").ConfigureAwait(false);
        cases.Is("E10", "the lost line is counted", site.Log.Lines.Any(static line => line.Contains("log-lost", StringComparison.Ordinal) && line.Contains("1 log line", StringComparison.Ordinal)), string.Join("\n", site.Log.Lines));
        site.Clock.NextMinute();
        site.Log.Clear();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + site.Port) };
        for (int at = 0; at < 2000; at++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "/me");
            message.Headers.Host = RawClient.Site;
            using HttpResponseMessage answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }

        cases.Is("E8", "refusals are counted, not written", site.Log.Lines.Count == 2 * RefusedLog.WrittenEachMinute, site.Log.Lines.Count);
        site.Clock.NextMinute();
        await site.Get("/items").ConfigureAwait(false);
        bool counted = site.Log.Lines.Any(static line => line.Contains("\"what\":\"no-login GET /me\",\"repeated\":300", StringComparison.Ordinal))
            && site.Log.Lines.Any(static line => line.Contains("\"what\":\"too-many GET /me\",\"repeated\":1700", StringComparison.Ordinal));
        cases.Is("E8", "the counts are written the next minute", counted, string.Join("\n", site.Log.Lines.TakeLast(3)));
        cases.Done();
    }

    [GeneratedRegex(@"select |10\.0\.0|\.agni|\.cs|Exception|/srv|System\.| at |secret|rates\.example|requires|web\.agni")]
    private static partial Regex Internal();

    [GeneratedRegex("\"number\":\"(\\w+)\"")]
    private static partial Regex Number();
}
