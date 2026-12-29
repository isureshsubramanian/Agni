using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Tests.Data;

internal static class DataTests
{
    private static readonly string[] TwoCounts = ["1", "2"];

    private static readonly Field[] Fields =
    [
        new("title", Field.TextKind, 1, 4, true),
        new("count", Field.NumberKind, long.MinValue, long.MaxValue, false),
        new("ready", Field.YesNoKind, 0, 0, false),
    ];

    [Test]
    private static Task Taken_reports_the_fields_together(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Field[] declared = [.. Fields];
        FormFields form = new(declared);
        declared[0] = new("other", Field.TextKind, 0, 0, false);
        Check.True(form.Fields.SequenceEqual(Fields), "The form keeps the declared fields and bounds.");
        (string Title, string Number, string Ready, string Json)[] equivalent =
        [
            ("日本語", "-0", "false", """{"title":"日本語","count":0,"ready":false}"""),
            ("😀😀😀😀", "9223372036854775807", "true", """{"title":"😀😀😀😀","count":9223372036854775807,"ready":true}"""),
            (@"\n", "-9223372036854775808", "true", """{"title":"\\n","count":-9223372036854775808,"ready":true}"""),
            ("abcde", "1", "true", """{"title":"abcde","count":1,"ready":true}"""),
            ("", "1", "true", """{"title":"","count":1,"ready":true}"""),
        ];
        foreach (var row in equivalent)
        {
            FormCollection values = new(new(StringComparer.OrdinalIgnoreCase)
            {
                ["ready"] = row.Ready, ["count"] = row.Number, ["title"] = row.Title,
            });
            Check.Equal(Take(row.Json), form.Check(values));
        }

        FormCollection[] invalid =
        [
            new(new() { ["title"] = "a", ["ready"] = "true" }),
            new(new(StringComparer.OrdinalIgnoreCase) { ["Title"] = "a", ["count"] = "1", ["ready"] = "true" }),
            new(new() { ["title"] = "a", ["count"] = "1", ["ready"] = "true", ["extra"] = "b" }),
            new(new() { ["title"] = "a", ["count"] = new(TwoCounts), ["ready"] = "true" }),
            new(new() { ["title"] = "a", ["count"] = "01", ["ready"] = "true" }),
            new(new() { ["title"] = "a", ["count"] = "9223372036854775808", ["ready"] = "true" }),
            new(new() { ["title"] = "a", ["count"] = "1", ["ready"] = "1" }),
            new(new() { ["title"] = "\uD800", ["count"] = "1", ["ready"] = "true" }),
            new(new() { ["title"] = "a", ["count"] = "1", ["ready"] = "true" },
                new FormFileCollection { new FormFile(Stream.Null, 0, 0, "file", "note") }),
        ];
        foreach (FormCollection values in invalid)
        {
            Check.True(form.Check(values) is null, "The form is not a single declared record.");
        }

        Refusal refusal = Refuse("""{"count":"inside","is_admin":true,"count":1}""", 422);
        foreach (string mistake in new[] { "missing field title", "missing field ready", "unknown field is_admin", "doubled field count", "wrong field count (a whole number)" })
        {
            Check.Contains(mistake, refusal.Sentence);
        }

        Check.Contains("missing a personal field", refusal.Detail);
        Check.Contains("wrong count", refusal.Detail);
        foreach (string secret in new[] { "title", "inside", "is_admin" })
        {
            Check.True(!refusal.Detail.Contains(secret, StringComparison.Ordinal), "the log omits private data");
        }

        _ = Refuse("""{"title":"a","count":1,"ready":false,"is_admin":true}""", 422);
        _ = Refuse("""{"title":"a","count":1,"\u0063ount":2,"ready":false}""", 422);
        _ = Refuse("""{"title":"a","count":1,"ready":0}""", 422);
        Check.Contains("unknown field title_x", Refuse("""{"title?x":1}""", 422).Sentence);
        Check.Contains("wrong field title (a text with 1 to 4 letters, without control characters)", Refuse("""{"title":"a\u0000","count":1,"ready":true}""", 422).Sentence);
        Check.Contains("wrong field title (a text with 1 to 4 letters, without control characters)", Refuse("""{"title":"abcde","count":1,"ready":true}""", 422).Sentence);
        Check.Contains("wrong field size (a whole number from 2 to 5)", DataCheck.CheckTaken("""{"size":6}"""u8.ToArray(), [new("size", Field.NumberKind, 2, 5, false)]).Refusal!.Sentence);
        string longName = "abc\n" + new string('d', 80) + "?inside";
        string many = string.Join(',', Enumerable.Range(0, 25).Select(i => $"\"unknown{i:D2}\":0"));
        Refusal limited = Refuse("{\"title\":\"a\",\"count\":0,\"ready\":true," + JsonSerializer.Serialize(longName) + ":true," + many + "}", 422);
        Check.Contains("abc_" + new string('d', 46), limited.Sentence);
        Check.True(!limited.Sentence.Contains(new string('d', 47), StringComparison.Ordinal), "a name is capped");
        Check.True(!limited.Sentence.Contains("inside", StringComparison.Ordinal), "a name is cleaned");
        Check.Equal(20, limited.Sentence.Split(", ", StringSplitOptions.None).Length);
        Check.True(!limited.Sentence.Contains("unknown19", StringComparison.Ordinal), "the list is capped");

        return Task.CompletedTask;
    }

    [Test]
    private static Task Json_structure_and_whole_numbers_are_checked(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string broken in new[]
        {
            "", "{", "{} {}", "{}/" + "* note *" + "/", "{\"title\":\"a\",}", "{\"title\":01}",
            "{\"extra\":" + new string('[', 1_000) + "0" + new string(']', 1_000) + "}",
            """{"extra":{"a":1,"a":2}}""",
        })
        {
            _ = Refuse(broken, 400);
        }

        string Depth(int arrays) => "{\"extra\":" + new string('[', arrays) + "0" + new string(']', arrays) + "}";
        _ = Refuse(Depth(31), 422);
        _ = Refuse(Depth(32), 400);
        _ = Refuse("[" + string.Join(',', Enumerable.Repeat("0", 100_000)) + "]", 422);
        _ = Refuse("true", 422);
        foreach (string number in new[] { "1e5", "1.0", "9223372036854775808", "-9223372036854775809", new string('9', 15_000) })
        {
            _ = Refuse("{\"title\":\"a\",\"ready\":false,\"count\":" + number + "}", 422);
        }

        foreach ((string number, string expected) in new[] { ("-0", "0"), ("9223372036854775807", "9223372036854775807"), ("-9223372036854775808", "-9223372036854775808") })
        {
            string input = "{\"ready\":true,\"count\":" + number + ",\"title\":\"a\"}";
            Check.Equal(new DataResult("{\"title\":\"a\",\"count\":" + expected + ",\"ready\":true}", null), Take(input));
        }

        Field[] small = [new("n", Field.NumberKind, -2, 3, false)];
        foreach (string input in new[] { """{"n":-3}""", """{"n":4}""" })
        {
            Check.Equal(422, DataCheck.CheckTaken(Encoding.UTF8.GetBytes(input), small).Refusal?.Status);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Text_uses_unicode_scalars_and_refuses_bad_input(CancellationToken cancellationToken)
    {
        {
            var pageTextRows = new (PageTextElement Element, string Text, string? Title, string? Expected)[]
            {
                (PageTextElement.Paragraph, "Hello, world.", null, "<p>Hello, world.</p>"),
                (PageTextElement.Strong, "<b>1 & 2</b>", null, "<strong>&lt;b&gt;1 &amp; 2&lt;/b&gt;</strong>"),
                (PageTextElement.Heading1, "Grüße 東京 😀", null, "<h1>Gr&#xFC;&#xDF;e &#x6771;&#x4EAC; &#x1F600;</h1>"),
                (PageTextElement.Span, "Note", "Say \"hi\" & 'bye'", "<span title=\"Say &quot;hi&quot; &amp; &#x27;bye&#x27;\">Note</span>"),
                ((PageTextElement)999, "Rejected", null, null),
            };

            foreach (var row in pageTextRows)
            {
                string? actual;

                try
                {
                    actual = new PageText().Append(row.Element, row.Text, row.Title).ToString();
                }
                catch (System.ArgumentOutOfRangeException)
                {
                    actual = null;
                }

                Check.True(
                    string.Equals(row.Expected, actual, System.StringComparison.Ordinal),
                    $"Element {row.Element}: expected '{row.Expected ?? "rejection"}', got '{actual ?? "rejection"}'.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        foreach (byte[] bytes in new[]
        {
            new byte[] { 0xef, 0xbb, 0xbf, (byte)'{', (byte)'}' },
            [.. "{\"title\":\""u8, 0xc0, 0xaf, .. "\"}"u8],
            [.. "{\"extra\":[\""u8, 0xed, 0xa0, 0x80, .. "\"]}"u8],
            [.. "{\"title\":\""u8, 0, .. "\"}"u8],
        })
        {
            Check.Equal(400, DataCheck.CheckTaken(bytes, Fields).Refusal?.Status);
        }

        foreach (string broken in new[] { """{"title":"\uD800"}""", """{"\uDC00":true}""", """{"extra":["\uD800x"]}""" })
        {
            _ = Refuse(broken, 400);
        }

        foreach (string text in new[] { "", "abcde", """\u0000""", """\u007f""", """\u0085""", """\uFFFE""", """\uFFFF""", """\uFDD0""", """\uD83F\uDFFF""" })
        {
            _ = Refuse("{\"title\":\"" + text + "\",\"count\":0,\"ready\":true}", 422);
        }

        foreach (string text in new[] { "🌍abc", """\uD83C\uDF0Dabc""", """a\t\r\n""" })
        {
            DataResult result = Take("{\"title\":\"" + text + "\",\"count\":0,\"ready\":true}");
            Check.Equal<Refusal?>(null, result.Refusal);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Empty_schemas_use_empty_text(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check.Equal(new DataResult("", null), DataCheck.CheckTaken(ReadOnlyMemory<byte>.Empty, []));
        foreach (string body in new[] { " ", "{}", "null" })
        {
            Check.Equal(422, DataCheck.CheckTaken(Encoding.UTF8.GetBytes(body), []).Refusal?.Status);
        }

        Check.Equal(("", true, ""), DataCheck.CheckGiven("", []));
        Check.Equal(("", true, "an answer text that no field declares"), DataCheck.CheckGiven("inside", []));

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Media_type_is_checked_before_reading_the_body(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        foreach ((string? type, int status) in new (string?, int)[]
        {
            (null, 415), ("text/plain", 415), ("application/problem+json", 415),
            ("application/json; charset=utf-16", 415), ("application/json; other=utf-8", 415),
            ("application/json; charset=utf-8; charset=utf-8", 415), ("application/json, text/plain", 400),
            ("application/json; charset=\"UTF-8\"", 200), ("Application/JSON", 200),
        })
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/echo");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", site.Keys["ann"]);
            request.Content = new ByteArrayContent(status == 200 ? """{"title":"a","count":1}"""u8.ToArray() : "broken"u8.ToArray());
            if (type is not null)
            {
                Check.True(request.Content.Headers.TryAddWithoutValidation("Content-Type", type), "the header was provided");
            }

            using HttpResponseMessage response = await site.Client.SendAsync(request, cancellationToken);
            Check.Equal(status, (int)response.StatusCode, type);
        }

        HttpRequest empty = new DefaultHttpContext().Request;
        empty.ContentLength = 0;
        empty.ContentType = "text/plain";
        Check.Equal<Refusal?>(null, DataCheck.JudgeType(empty));

        using HttpRequestMessage oversized = new(HttpMethod.Post, "/echo");
        oversized.Headers.Authorization = new AuthenticationHeaderValue("Bearer", site.Keys["ann"]);
        oversized.Content = new ByteArrayContent(new byte[20_000]);
        using HttpResponseMessage oversizedResponse = await site.Client.SendAsync(oversized, cancellationToken);
        Check.Equal(415, (int)oversizedResponse.StatusCode);

        using HttpRequestMessage chunked = new(HttpMethod.Post, "/echo");
        chunked.Headers.Authorization = new AuthenticationHeaderValue("Bearer", site.Keys["ann"]);
        chunked.Headers.TransferEncodingChunked = true;
        chunked.Content = new ByteArrayContent("broken"u8.ToArray());
        using HttpResponseMessage chunkedResponse = await site.Client.SendAsync(chunked, cancellationToken);
        Check.Equal(415, (int)chunkedResponse.StatusCode);
    }

    [Test]
    private static Task Given_checks_the_fields_and_drops_extras(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string clean, bool right, string detail) = DataCheck.CheckGiven("""{"ready":true,"extra":{"value":"inside"},"count":3,"title":"a"}""", Fields);
        Check.Equal(("""{"title":"a","count":3,"ready":true}""", true, "unknown field"), (clean, right, detail));
        foreach (string answer in new[]
        {
            "inside", "{}", "[]", """{"title":"abcde","count":1.0,"ready":"false"}""",
            """{"title":"a","count":1,"ready":true,"title":"b"}""",
            """{"title":"a","count":1,"ready":true,"extra":0,"extra":1}""",
            """{"title":"\uD800","count":1,"ready":true}""",
            "{\"title\":\"\uD800\",\"count\":1,\"ready\":true}",
        })
        {
            (clean, right, detail) = DataCheck.CheckGiven(answer, Fields);
            Check.Equal(("", false), (clean, right));
            Check.True(detail.Length > 0 && !detail.Contains("inside", StringComparison.Ordinal), "the invalid answer has a log reason");
        }

        string letters = new('\u0939', 1000);
        Check.Equal("{\"title\":\"" + letters + "\"}", DataCheck.CheckGiven("{\"title\":\"" + letters + "\"}", [new("title", Field.TextKind, 0, 1000, false)]).Clean);
        Check.DoesNotContain("<", DataCheck.CheckGiven("""{"title":"<b>"}""", [new("title", Field.TextKind, 0, 1000, false)]).Clean);
        (_, _, detail) = DataCheck.CheckGiven("""{"title":42,"count":1,"ready":true}""", Fields);
        Check.Equal("wrong a personal field", detail);

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Replies_only_send_checked_text(CancellationToken cancellationToken)
    {
        string[] paths = ["nonsense", "large", "escaped-large", "bad-status", "high-status", "partial", "undefined", "no-content", "empty", "refused"];
        SiteAddress[] additions = [.. paths.Select(path => new SiteAddress("GET", "/data-" + path, SiteAddress.Everybody, [],
            path == "empty" ? [] : [new("greeting", Field.TextKind, 0, 200_000, false)], 0))];
        Site setup = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses, .. additions] };
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, setup);
        foreach (string path in paths.Where(path => path != "empty").Select(path => "/data-" + path).Prepend("/end"))
        {
            int expected = path == "/data-refused" ? 422 : 500;
            (int status, string body) = await site.SendAsync("GET", path, null, null, cancellationToken);
            Check.Equal(expected, status, path);
            using JsonDocument failure = JsonDocument.Parse(body);
            Check.Equal(expected, failure.RootElement.GetProperty("status").GetInt32());
            Check.True(failure.RootElement.GetProperty("request").GetString() is { Length: 9 }, "a request number is sent");
            Check.True(!body.Contains("inside", StringComparison.Ordinal), "the copy's text stays inside");
        }

        Check.Equal((204, ""), await site.SendAsync("GET", "/data-empty", null, null, cancellationToken));
        Check.Equal((200, """{"greeting":"hello"}"""), await site.SendAsync("GET", "/extra", null, null, cancellationToken));
        using (HttpResponseMessage without = await site.Client.GetAsync(new Uri("/data-empty", UriKind.Relative), cancellationToken))
        {
            Check.True(!without.Content.Headers.Contains("Content-Type"), "an empty answer has no type");
        }

        await CheckReplyLogAsync(site, cancellationToken);
        Check.True((await site.LogAsync("WEB-0900", cancellationToken)).Any(static line => line.GetProperty("detail").GetString()!.StartsWith("the program answered with status", StringComparison.Ordinal)), "the log names the status");

        Field[] wide = [new("title", Field.TextKind, 1, 10_000_000, false)];
        Site large = WebSite.Usual with { Addresses = [new("GET", "/hello", SiteAddress.Everybody, [], [new("greeting", Field.TextKind, 0, 200, false)], 0), new("POST", "/echo", SiteAddress.SignedIn, wide, wide, 10_000_000)] };
        await using WebSite one = await WebSite.OpenAsync(cancellationToken, large, "copies = 1\nbody_bytes = 10_000_000");
        Check.Equal(413, (await one.SendAsync("POST", "/echo", "ann", $$"""{"title":"{{new string('<', 3_000_000)}}"}""", cancellationToken)).Status);
        Check.Equal(200, (await one.SendAsync("GET", "/hello", null, null, cancellationToken)).Status);
    }

    private static async Task CheckReplyLogAsync(WebSite site, CancellationToken cancellationToken)
    {
        for (int tries = 0; tries < 50; tries++)
        {
            string[] lines = OpenLog.Lines(Path.Combine(site.Folder, "logs", "security.log"));
            if (lines.Any(static line => line.Contains("unknown field", StringComparison.Ordinal)))
            {
                Check.True(lines.All(static line => !line.Contains("inside", StringComparison.Ordinal)), "the log omits answer values");
                return;
            }

            await Task.Delay(20, cancellationToken);
        }

        Check.Fail("The filtered answer was not logged.");
    }

    [Test]
    private static Task Mutated_bodies_are_safe_and_cleaning_is_repeatable(CancellationToken cancellationToken)
    {
        bool longRun = Environment.GetEnvironmentVariable("AGNI_F65_LONG_RUN") == "1";
        int rounds = longRun ? 1_000_000 : 400_000;
        byte[][] seeds = [
            """{"title":"a","count":0,"ready":true}"""u8.ToArray(),
            """{"ready":false,"title":"🌍","count":-0}"""u8.ToArray(),
            """{"title":"\uD83C\uDF0D","count":9223372036854775807,"ready":true}"""u8.ToArray(),
        ];
        Random random = new(650065);
        Stopwatch timer = Stopwatch.StartNew();
        byte[] bytes = new byte[100];
        int accepted = 0;
        for (int i = 0; i < rounds; i++)
        {
            if ((i & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Check.True(timer.Elapsed < TimeSpan.FromSeconds(longRun ? 60 : 5), "the mutation run finished within its time limit");
            }

            byte[] seed = seeds[random.Next(seeds.Length)];
            int length = seed.Length;
            seed.CopyTo(bytes, 0);
            int changes = random.Next(1, 5);
            for (int j = 0; j < changes; j++)
            {
                int at = random.Next(length + 1);
                switch (random.Next(3))
                {
                    case 0 when at < length:
                        bytes[at] = (byte)random.Next(256);
                        break;
                    case 1 when at < length:
                        bytes.AsSpan(at + 1, length - at - 1).CopyTo(bytes.AsSpan(at));
                        length--;
                        break;
                    default:
                        bytes.AsSpan(at, length - at).CopyTo(bytes.AsSpan(at + 1));
                        bytes[at] = (byte)random.Next(256);
                        length++;
                        break;
                }
            }

            DataResult result = DataCheck.CheckTaken(bytes.AsMemory(0, length), Fields);
            if (result.Refusal is null)
            {
                accepted++;
                Check.Equal(result, Take(result.Clean));
            }
        }

        Check.True(accepted > 0, "the mutations included valid bodies");
        Check.True(timer.Elapsed < TimeSpan.FromSeconds(longRun ? 60 : 5), "the mutation run finished within its time limit");
        if (longRun)
        {
            Console.WriteLine(FormattableString.Invariant($"Mutations {rounds}, accepted {accepted}, seconds {timer.Elapsed.TotalSeconds:F2}"));
        }

        return Task.CompletedTask;
    }

    private static DataResult Take(string body) => DataCheck.CheckTaken(Encoding.UTF8.GetBytes(body), Fields);

    private static Refusal Refuse(string body, int status)
    {
        DataResult result = Take(body);
        Check.Equal(status, result.Refusal?.Status);
        Check.Equal("", result.Clean);
        return result.Refusal!;
    }
}
