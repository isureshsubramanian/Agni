using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Data.Checks;
using AgniWeb.Front;
using Microsoft.AspNetCore.DataProtection;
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
        foreach (string engine in new[] { "Sqlite", "Postgres", "SqlServer" })
        {
            string listing = ReviewedOperations.ProposedCommands(engine)["unfinished"];
            Check.Contains("ready in (0,2)", listing);
            Check.Contains("order by file_id", listing);
            Check.Contains(engine == "SqlServer" ? "top (32)" : "limit 32", listing);
            Check.Contains(engine == "Postgres" ? "person_id=$2" : "person_id=@p2", listing);
        }

        string exampleId = new('a', 32);
        foreach ((ServiceVerb verb, string? value, int size, bool allowed) in new (ServiceVerb, string?, int, bool)[]
        {
            (ServiceVerb.Prepare, null, 0, true), (ServiceVerb.Prepare, "extra", 0, false),
            (ServiceVerb.Call, "GET /lookup", 0, true), (ServiceVerb.Call, null, 0, false),
            (ServiceVerb.Upload, null, 3, true), (ServiceVerb.Upload, null, 0, false),
            (ServiceVerb.Read, exampleId, 0, true), (ServiceVerb.Read, exampleId, 1, false),
            (ServiceVerb.Remove, exampleId, 0, true), (ServiceVerb.Remove, null, 0, false),
            (ServiceVerb.Submit, "ab-C_1", 4, true), (ServiceVerb.Submit, "two, values", 4, false),
        })
        {
            ServiceMessage sample = new("review", verb, "item", "actor", 41, value);
            Check.Equal(allowed, sample.Valid(size));
            Check.True(!(sample with { Person = 0 }).Valid(size), "verified actor required");
            if (allowed)
            {
                byte[] binary = [0, 255, 3, 128];
                byte[] packed = sample.Pack(binary.AsMemory(0, size));
                var decoded = ServiceMessage.Read(packed);
                Check.Equal(sample, decoded.Message);
                Check.True(decoded.Body.Span.SequenceEqual(binary.AsSpan(0, size)), "unaltered binary data");
                Check.True(ServiceMessage.Read(packed.AsMemory(0, 5)).Message is null, "incomplete metadata");
            }
        }

        ExampleClock issued = new() { Seconds = 100 };
        var protection = new EphemeralDataProtectionProvider();
        var application = Guid.NewGuid();
        var operation = new OperationStore.Operation(Guid.NewGuid(), TimeSpan.FromSeconds(10), 256);
        RequestNumbers numbers = new(protection, application, operation, issued);
        var ticket = numbers.Issue(41) ?? throw new InvalidOperationException();
        var original = numbers.Verify(41, ticket) ?? throw new InvalidOperationException();
        Check.True(original.Person == 41 && original.Number != Guid.Empty && original.Issued == issued.GetUtcNow(), "issued by Agni");
        Check.True(numbers.Issue(0) is null && numbers.Issue(41) != ticket, "valid person and unique number");
        foreach (var (app, rule, person, seconds, valid) in new[]
        {
            (application, operation, 41, 100, true),
            (application, operation, 41, 109, true),
            (application, operation, 41, 110, false),
            (application, operation, 41, 99, false),
            (application, operation, 42, 100, false),
            (Guid.NewGuid(), operation, 41, 100, false),
            (application, operation with { Id = Guid.NewGuid() }, 41, 100, false),
            (application, operation with { Retention = TimeSpan.FromDays(1) }, 41, 100, false),
            (application, operation with { MostBytes = 512 }, 41, 100, false)
        })
        {
            issued.Seconds = seconds;
            RequestNumbers reopened = new(protection, app, rule, issued);
            Check.Equal(valid ? original : null, reopened.Verify(person, ticket), "request number scope");
        }

        foreach (string invalid in new[] { "", "bad", ticket + "=", new string('x', 4096) })
        {
            Check.True(numbers.Verify(41, invalid) is null, "invalid number");
        }

        foreach (var row in FilesRows.All)
        {
            ReservedBytes? reserved = ReservedBytes.TryReserve(row.Stored, row.Requested, row.Limit);
            Check.Equal(row.Released, reserved?.ReleaseAfter(row.Actual), "reserved and released bytes");
        }

        foreach (var row in JsonRows.All)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(row.Body);
            string? value = CheckedReply.Read(row.Status, row.Media, bytes, bytes.Length, static json =>
                json.TryGetProperty("n", out JsonElement field) && field.ValueKind == JsonValueKind.String
                    ? field.GetString() : null, cancellationToken);
            Check.Equal(row.Result, value, "external answer");
        }

        foreach (var row in ApprovalRows.All)
        {
            var names = ReviewedDestinations.Select(row.Requested, row.Reviewed.ToHashSet(StringComparer.Ordinal), row.Maximum, cancellationToken);
            Check.Equal(row.Accepted, names is not null, "reviewed destinations");
        }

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

        (string Text, string Expected)[] valid =
        [
            ("🌍abc", "🌍abc"),
            ("""\uD83C\uDF0Dabc""", "🌍abc"),
            ("""a\t\r\n""", "a\t\r\n"),
            ("東京😀ß", "東京😀ß"),
            ("""<b>&""", "<b>&"),
            ("""\u003cb\u003e\u0026""", "<b>&"),
            ("""\"\\'""", "\"\\'"),
        ];
        foreach ((string text, string expected) in valid)
        {
            DataResult result = Take("{\"title\":\"" + text + "\",\"count\":0,\"ready\":true}");
            Check.Equal<Refusal?>(null, result.Refusal);
            Check.Equal(expected, JsonElement.Parse(result.Clean).GetProperty("title").GetString());
            Check.Equal((result.Clean, true, ""), DataCheck.CheckGiven(result.Clean, Fields));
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
        byte[] digest = System.Security.Cryptography.SHA256.HashData("abc"u8);
        foreach (var (contents, expectedSize, maximumSize, accepted) in new[]
        {
            ("abc", 3, 3, true), ("abd", 3, 3, false), ("abcd", 3, 4, false),
            ("ab", 3, 3, false), ("abc", 3, 2, false), ("", 3, 3, false), ("aba", 3, 3, false)
        })
        {
            using MemoryStream stored = new(Encoding.UTF8.GetBytes(contents));
            var result = await StoredContent.ReadAsync(stored, expectedSize, maximumSize, digest, cancellationToken);
            Check.Equal(accepted, result is not null, "confirmed stored content");
        }

        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGMQUDAAAACkAGE0Zn1yAAAAAElFTkSuQmCC");
        byte[] gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        byte[] jpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAAPwA//9k=");
        byte[] webp = Convert.FromHexString("524946461A000000574542505650384C0D0000002F000000000710FD8FFE07000000");

        byte[] chunk = Convert.FromHexString("0000000B744558744E6F74650073616D706C653B73FD51");
        byte[] taggedPng = [.. png[..33], .. chunk, .. png[33..]];
        byte[] taggedGif = [.. gif[..^1], 33, 254, 6, .. "sample"u8, 0, 59];
        string webRoot = Path.GetFullPath("site");
        string generated = StoredName.Create();
        Check.True(StoredName.Valid(generated), "generated ID");
        Check.True(StoredName.Place(webRoot, webRoot, generated) is null, "same directory");
        Check.True(StoredName.Place(Path.Join(webRoot, "x"), webRoot, generated) is null, "nested directory");
        Check.True(StoredName.Place(webRoot, Path.Join(webRoot, "x"), generated) is null, "parent directory");
        Check.True(!StoredName.Valid("readme.txt"), "no supplied name");
        foreach (var (kind, input, expected) in new[]
        {
            (FileKind.Png, taggedPng, png), (FileKind.Gif, taggedGif, gif),
            (FileKind.Jpeg, jpeg, new byte[] { 255, 216 }.Concat(jpeg.Skip(20)).ToArray()),
            (FileKind.Webp, webp, webp)
        })
        {
            byte[]? scanned = null;
            FileClearance scanner = new(async (stream, token) =>
            {
                using MemoryStream captured = new();
                await stream.CopyToAsync(captured, token);
                scanned = captured.ToArray();
                return ScanVerdict.Clean;
            });
            using MemoryStream source = new(input);
            await using var upload = await StagedUpload.PrepareAsync(source, input.Length, new(input.Length, 0, input.Length),
                input.Length, 1, kind, scanner, webRoot, cancellationToken);
            Check.True(upload is not null && scanned is not null && scanned.AsSpan().SequenceEqual(expected), kind + " scan and clean");
            Check.Equal((long)input.Length - expected.Length, upload!.BytesToRelease);
            Check.True(await upload.DownloadAsync(new(upload.Name, FileDownloadDecision.Denied), cancellationToken) is null, "denied");
            Check.True(await upload.DownloadAsync(new("different", FileDownloadDecision.Allowed), cancellationToken) is null, "different file");
            var download = await upload.DownloadAsync(new(upload.Name, FileDownloadDecision.Allowed), cancellationToken);
            Check.True(download is not null && download.Content.AsSpan().SequenceEqual(expected), kind + " exact delivery");
            Check.Contains("attachment", download!.Headers["Content-Disposition"]);
        }

        foreach (string scenario in new[] { "wrong kind", "too large", "incomplete", "pixels", "partial scan", "pending", "offline" })
        {
            FileClearance scanner = new(async (stream, token) =>
            {
                if (scenario != "partial scan")
                {
                    await stream.CopyToAsync(Stream.Null, token);
                }

                return scenario switch
                {
                    "pending" => ScanVerdict.Pending,
                    "offline" => ScanVerdict.Unavailable,
                    _ => ScanVerdict.Clean,
                };
            });
            using MemoryStream source = new(png);
            await using var upload = await StagedUpload.PrepareAsync(source, scenario == "incomplete" ? png.Length + 1 : null,
                new(1000, 0, 1000), scenario == "too large" ? png.Length - 1 : 1000, scenario == "pixels" ? 0 : 1,
                scenario == "wrong kind" ? FileKind.Jpeg : FileKind.Png, scanner, webRoot, cancellationToken);
            Check.True(upload is null, scenario);
        }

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
        DateTimeOffset issued = DateTimeOffset.UnixEpoch.AddDays(2);
        foreach (var (keep, age, valid) in new[]
        {
            (500, 499, true), (500, 500, false), (500, 501, false), (500, -1, false), (0, 0, false),
        })
        {
            long? due = SavedLifetime.End(issued, TimeSpan.FromMilliseconds(keep), issued.AddMilliseconds(age));
            Check.Equal(valid ? issued.ToUnixTimeMilliseconds() + keep : null, due, "request retention");
        }

        Check.True(SavedLifetime.End(issued, TimeSpan.FromTicks(1), issued) is null, "no fractional milliseconds");
        Check.True(SavedLifetime.End(issued, TimeSpan.MaxValue, issued) is null, "no overflow");

        foreach (var row in RepeatsRows.All)
        {
            Check.Equal(row.Expected, RequestClaim.Decide(row.State, row.Current, row.Accepted, row.Allowed));
        }

        RequestIdentity identity = new("a", "1");
        byte[] response = [4, 5];
        RecordedAnswer stored = new(identity, "one", response, response.Length);
        response[0] = 0;
        foreach (var (person, number, content, state, authorized, maximum, match) in new[]
        {
            ("a", "1", "one", ClaimState.Completed, true, 2, true),
            ("b", "1", "one", ClaimState.Completed, true, 2, false),
            ("a", "2", "one", ClaimState.Completed, true, 2, false),
            ("a", "1", "two", ClaimState.Completed, true, 2, false),
            ("a", "1", "one", ClaimState.Completed, false, 2, false),
            ("a", "1", "one", ClaimState.Pending, true, 2, false),
            ("a", "1", "one", ClaimState.Completed, true, 1, false),
        })
        {
            byte[]? returned = stored.CopyIfMatch(new(person, number), content, state, authorized, maximum);
            Check.Equal(match, returned is not null);
            if (returned is not null)
            {
                Check.Equal((byte)4, returned[0]);
                returned[0] = 0;
                Check.Equal((byte)4, stored.CopyIfMatch(identity, content, state, authorized, maximum)![0]);
            }
        }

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
        ExampleClock clock = new();
        ServicePause pause = new(clock, 1, TimeSpan.FromSeconds(2));
        using var older = pause.TryBegin()!;
        using var failed = pause.TryBegin()!;
        failed.Failure();
        older.Success();
        Check.True(pause.TryBegin() is null, "a late success cannot close the pause");
        clock.Seconds = 2;
        using var cancelled = pause.TryBegin()!;
        Check.True(pause.TryBegin() is null, "only one trial at a time");
        cancelled.Dispose();
        using var recovered = pause.TryBegin()!;
        recovered.Success();
        using var available = pause.TryBegin();
        Check.True(available is not null, "a successful current trial restores service");

        foreach (var (readOnly, transient, done, requested, expected) in new[]
        {
            (true, true, 0, 2, 2), (true, true, 0, 4, -1), (false, true, 0, 1, -1),
            (true, true, 1, 1, -1), (true, false, 0, 1, -1)
        })
        {
            TimeSpan? delay = CallRetry.Delay(readOnly, transient, done, 1, TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(requested));
            Check.Equal(expected == -1 ? null : TimeSpan.FromSeconds(expected), delay);
        }

        IPAddress sample = new(IPAddress.IPv6Loopback.GetAddressBytes(), 2);
        var frozen = DestinationSet.Freeze([sample], static a => a.ScopeId == 2, 1, cancellationToken)!;
        sample.ScopeId = 3;
        frozen[0].ScopeId = 4;
        Check.Equal(2L, frozen[0].ScopeId);
        Check.True(DestinationSet.Freeze([sample], static _ => false, 1, cancellationToken) is null, "all answers must be accepted");
        Check.True(DestinationSet.Freeze([sample, sample], static _ => true, 1, cancellationToken) is null, "too many answers");

        await using var history = new Limits.KeptLog();
        Field[] required = [new("value", Field.NumberKind, 1, 19, false)];
        CallPolicy lookup = new("lookup", "https://service.example/status", "GET", [], required, 0, 24, false);
        CallPolicy update = new("submit", "https://service.example/save", "POST", required, required, 48, 24, false);
        CallLimits bounds = new(TimeSpan.FromSeconds(5), 1, TimeSpan.Zero, 1, TimeSpan.FromSeconds(20), 1);
        foreach (var invalid in new[]
        {
            lookup with { Address = "http://service.example/status" },
            lookup with { Address = "https://service.example/status#more" },
            lookup with { Address = "https://localhost/status" },
            lookup with { Address = "https://service.example/other" },
            lookup with { Method = "POST" }, lookup with { Name = "other" },
            lookup with { Gives = [new("value", Field.NumberKind, 1, 20, false)] },
            lookup with { MaximumOutputBytes = 25 }, lookup with { HonorsRequestNumber = true }
        })
        {
            using var denied = ReviewedCall.Open(invalid, lookup, bounds, static _ => false, history);
            Check.True(denied is null, "call must match the exact approval");
        }

        foreach (string unavailable in new[] { "http://service.example/", "https://localhost/", "https://service.example/status#fragment" })
        {
            var siteRule = lookup with { Address = unavailable };
            using var rejected = ReviewedCall.Open(siteRule, siteRule, bounds, static _ => true, history);
            Check.True(rejected is null, "an unfit address cannot be approved");
        }

        Check.True(!ExternalAddress.Permitted(IPAddress.Loopback) && !ExternalAddress.Permitted(IPAddress.IPv6Loopback),
            "only public networks qualify");
        using (var transport = OutsideTransport.Create(new Uri(lookup.Address), static _ => false, bounds.Timeout))
        {
            Check.True(!transport.AllowAutoRedirect && !transport.UseProxy && !transport.UseCookies
                && transport.ConnectCallback is not null, "connections stay within the approved transport");
        }

        const string good = """{"value":7}""";
        foreach (var (policy, first, reply, retry, encoding, count, outcome) in new[]
        {
            (lookup, 200, good, "", "", 1, CallState.Complete),
            (lookup, 200, """{"value":20}""", "", "", 1, CallState.Unavailable),
            (lookup, 200, """{"value":1,"other":3}""", "", "", 1, CallState.Unavailable),
            (lookup, 200, """{"value":1,"value":2}""", "", "", 1, CallState.Unavailable),
            (lookup, 200, good + new string(' ', 24), "", "", 1, CallState.Unavailable),
            (lookup, 200, good, "", "gzip", 1, CallState.Unavailable),
            (lookup, 302, good, "", "", 1, CallState.Unavailable),
            (lookup, 503, good, "0", "", 2, CallState.Complete),
            (lookup, 503, good, "50", "", 1, CallState.Unavailable),
            (lookup, 503, good, "later", "", 1, CallState.Unavailable),
            (update, 503, good, "", "", 1, CallState.Uncertain),
            (update with { HonorsRequestNumber = true }, 503, good, "", "", 2, CallState.Complete),
            (update with { HonorsRequestNumber = true }, 400, good, "", "", 1, CallState.Uncertain)
        })
        {
            using var responder = new CallFixture(first, reply, retry.Length == 0 ? null : retry, encoding.Length == 0 ? null : encoding);
            using var outside = ReviewedCall.Bind(policy, policy, bounds, history, TimeProvider.System, _ => responder)
                ?? throw new InvalidOperationException();
            byte[] input = policy.Method == "GET" ? [] : Encoding.UTF8.GetBytes(good);
            var result = await outside.SendAsync(input, cancellationToken);
            Check.Equal(outcome, result.State, "reported result");
            Check.Equal(outcome == CallState.Complete ? good : null, result.Body, "returned only validated data");
            Check.Equal(count, responder.Sent.Count, "attempts");
            Check.True(responder.Sent.All(item => item == responder.Sent[0])
                && (responder.Sent[0].Key is not null) == policy.HonorsRequestNumber, "same number and body on repeat");
            if (outcome != CallState.Complete)
            {
                Check.Equal(CallState.Unavailable, (await outside.SendAsync(input, cancellationToken)).State, "service paused");
                Check.Equal(count, responder.Sent.Count, "no further attempt");
            }
        }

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
