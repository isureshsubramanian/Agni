using System.Text.RegularExpressions;
using Agni.TestRunner;

namespace Agni.Web.Tests.Server;

internal static partial class ValueTests
{
    private const string Fine = "{\"item_id\":1,\"quantity\":2,\"deliver_on\":\"2027-03-01\"}";
    private const string FormType = "application/x-www-form-urlencoded";

    private static readonly string[] s_named = ["item_id", "quantity", "given twice", "admin", "not known", "deliver_on", "is missing", "note"];

    [Test]
    private static async Task Values_in_the_address_and_headers_are_checked(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        var rows = new List<(string Id, string Address, string Headers, int Status, string? Has)>
        {
            ("V1", "/items/1001", "", 400, "must be from 1 to 1000"),
            ("V1", "/find?n=1001", "", 400, "must be from 1 to 1000"),
            ("V1", "/head", "X-Count: 1001\r\n", 400, "must be from 1 to 1000"),
            ("V2", "/find?n=1&n=2", "", 400, "given twice"),
            ("V2", "/find?n=1&%6e=2", "", 400, "given twice"),
            ("V2", "/head", "X-Count: 1\r\nX-Count: 2\r\n", 400, "given twice"),
            ("V2", "/head", "X-Count: 1, 2\r\n", 400, null),
            ("V3", "/find?n=1&utm=x", "", 200, null),
            ("V4", "/find?n=1", "", 200, "1||"),
            ("V4", "/find", "", 400, "is missing"),
            ("V4", "/head", "X-Count: 7\r\n", 200, "7"),
        };
        foreach (string number in new[] { "1e3", "%2b5", "+5", "%205", "5%20", "05", "", "99999999999999999999", "0x5", "5.0", "%D9%A5", "-0", "-" })
        {
            rows.Add(("V5", "/find?n=" + number, "", 400, null));
        }

        foreach ((string query, int status) in new[]
        {
            ("day=2027-02-29", 400), ("day=2028-02-29", 200), ("day=2027-2-9", 400), ("at=2027-03-01T10:30:00", 400), ("at=2027-03-01T10:30:00Z", 200),
            ("at=2027-03-01T24:00:00Z", 400), ("mail=a%40b.de", 200), ("mail=a%40b.de%0d%0aBcc:x%40y.de", 400), ("mail=a%40b%40c.de", 400), ("mail=%3Ca%40b.de%3E", 400),
        })
        {
            rows.Add(("V11", "/find?n=1&" + query, "", status, null));
        }

        foreach ((string id, string address, string headers, int status, string? has) in rows)
        {
            site.Clock.Advance(TimeSpan.FromSeconds(1));
            RawAnswer answer = await site.Get(address, headers).ConfigureAwait(false);
            cases.Is(id, address + " " + headers.Trim(), answer.Code == status && (has is null || answer.Text.Contains(has, StringComparison.Ordinal)), answer);
        }

        RawAnswer echo = await site.Get("/echo?t=%3Cscript%3Ealert(1)%3C/script%3E").ConfigureAwait(false);
        cases.Is("V12", "plain text", echo.Text.Contains("text/plain; charset=utf-8", StringComparison.Ordinal) && echo.Text.Contains("nosniff", StringComparison.Ordinal), echo);
        string many = string.Join('&', Enumerable.Range(0, 101).Select(static at => "x" + at + "=1"));
        RawAnswer crowded = await site.Get("/find?n=1&" + many).ConfigureAwait(false);
        cases.Is("V3", "at most 100 query values", crowded.Code == 400, crowded);
        cases.Done();
    }

    [Test]
    private static async Task Bodies_are_checked_by_type_shape_and_text(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        RawAnswer answer = await site.Post("/orders", Fine.Replace(":2,", ":1001,", StringComparison.Ordinal)).ConfigureAwait(false);
        cases.Is("V1", "body", answer.Code == 400 && answer.Text.Contains("must be from 1 to 1000", StringComparison.Ordinal) && answer.Text.Contains("\"quantity\"", StringComparison.Ordinal), answer);
        answer = await site.Post("/form", "email=a%40b.de&message=x&message=y", type: FormType).ConfigureAwait(false);
        cases.Is("V2", "form", answer.Code == 400 && answer.Text.Contains("given twice", StringComparison.Ordinal), answer);
        foreach (string? type in new[] { null, "text/plain", FormType, "application/json; charset=utf-16", "application/json-patch+json" })
        {
            answer = await site.Post("/orders", Fine, type: type).ConfigureAwait(false);
            cases.Is("V6", type ?? "none", answer.Code == 415, answer);
        }

        answer = await site.Post("/orders", Fine, type: "application/json; charset=UTF-8").ConfigureAwait(false);
        cases.Is("V6", "right type", answer.Code == 201 && answer.Text.Contains("Location: /orders/5", StringComparison.Ordinal) && answer.Body == "{\"id\":5}", answer);
        foreach (string packing in new[] { "gzip", "br", "deflate", "identity" })
        {
            answer = await site.Post("/orders", Fine, "Content-Encoding: " + packing + "\r\n").ConfigureAwait(false);
            cases.Is("V7", packing, answer.Code == 415, answer);
        }

        answer = await site.Post("/orders", "{\"item_id\":0,\"quantity\":\"2\",\"quantity\":3,\"admin\":true,\"note\":5}").ConfigureAwait(false);
        cases.Is("V8", "every problem is named", answer.Code == 400 && s_named.All(part => answer.Text.Contains(part, StringComparison.Ordinal)), answer);
        answer = await site.Post("/orders", "{" + string.Join(',', Enumerable.Range(0, 60).Select(static at => "\"x" + at + "\":1")) + "}").ConfigureAwait(false);
        cases.Is("V8", "at most 20 problems", NotKnown().Count(answer.Text) == 20, answer);
        answer = await site.Post("/orders", "{\"<script>\":1," + Fine[1..]).ConfigureAwait(false);
        cases.Is("V8", "an odd name is not repeated", answer.Code == 400 && !answer.Text.Contains("script", StringComparison.Ordinal), answer);
        foreach (string body in new[] { "", "{", "[]", "null", Fine + "x", Fine.Replace("}", ",}", StringComparison.Ordinal), "//a\n" + Fine, Fine.Replace("2,", "2.0,", StringComparison.Ordinal), Fine.Replace("2,", "2e0,", StringComparison.Ordinal), Fine.Replace(":2,", ":NaN,", StringComparison.Ordinal), Fine.Replace("\"2027-03-01\"", "\"\\ud800\"", StringComparison.Ordinal) })
        {
            answer = await site.Post("/orders", body).ConfigureAwait(false);
            cases.Is("V8", body, answer.Code == 400, answer);
        }

        answer = await site.Post("/form", "email=a%40b.de&message=hi", type: FormType).ConfigureAwait(false);
        cases.Is("V9", "form", answer.Code == 200 && answer.Body == "form", answer);
        answer = await site.Post("/say", "message=\u00f0\u009f\u0098\u0080+%F0%9F%98%80+%2B", type: FormType).ConfigureAwait(false);
        cases.Is("V9", "raw and escaped emoji", answer.Code == 200 && answer.Body == "\u00f0\u009f\u0098\u0080 \u00f0\u009f\u0098\u0080 +", answer);
        answer = await site.Post("/form", string.Join('&', Enumerable.Range(0, 101).Select(static at => "f" + at + "=1")), type: FormType).ConfigureAwait(false);
        cases.Is("V9", "101 fields", answer.Code == 400 && answer.Text.Contains("too many fields", StringComparison.Ordinal), answer);
        answer = await site.Post("/form", "email=a%40b.de&message=hi&extra=1", type: FormType).ConfigureAwait(false);
        cases.Is("V9", "unknown field", answer.Code == 400 && answer.Text.Contains("not known", StringComparison.Ordinal), answer);
        answer = await site.Post("/orders", Fine.Replace("}", ",\"note\":\"\u00ff\"}", StringComparison.Ordinal)).ConfigureAwait(false);
        cases.Is("V10", "not UTF-8", answer.Code == 400, answer);
        answer = await site.Post("/form", "email=a%40b.de&message=%ff", type: FormType).ConfigureAwait(false);
        cases.Is("V10", "form not UTF-8", answer.Code == 400, answer);
        foreach (string text in new[] { "%00", "\0", "%", "%4", "%u0041", "%c0%af", "%ed%a0%80", "%f0%9f", "%0a", "%25", "a=b", "+%2B" })
        {
            RawAnswer form = await site.Post("/say", "message=" + text, type: FormType).ConfigureAwait(false);
            RawAnswer query = await site.Get("/echo?t=" + text).ConfigureAwait(false);
            cases.Is("V10", "form and query agree on " + text, form.Code == query.Code && (form.Code == 400 || form.Body == query.Body), form + " " + query);
        }

        answer = await site.Post("/items", "x", type: "text/plain").ConfigureAwait(false);
        cases.Is("V6", "no body expected", answer.Code == 405, answer);
        answer = await site.Raw(RawClient.Request("GET", "/items", body: "xx", type: "text/plain"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("V6", "a body on get", answer.Code == 400, answer);
        answer = await site.Post("/upload-file", "photo", type: "image/png").ConfigureAwait(false);
        string? saved = site.State.LastUpload;
        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        cases.Is("V13", "a file body is saved and then removed", answer.Code == 200 && answer.Body == "photo" && saved is not null && !File.Exists(saved), answer);
        site.Log.Clear();
        answer = await site.Post("/upload-blocked", "photo", type: "image/png").ConfigureAwait(false);
        string blocked = site.State.LastUpload!;
        bool freed = await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 0 && site.Server.Layer.Holding == 0 && site.Log.Lines.Count == 2, 2000, cancellationToken).ConfigureAwait(false);
        bool told = site.Log.Lines.Any(static line => line.Contains("upload-kept", StringComparison.Ordinal)) && site.Log.Lines.Any(static line => line.Contains("POST /upload-blocked", StringComparison.Ordinal));
        cases.Is("V13", "a file that cannot be removed frees its place and is logged", answer.Code == 200 && freed && told, site.Server.Layer.Running + " " + string.Join("\n", site.Log.Lines));
        site.Clock.NextMinute();
        site.Clock.NextMinute();
        cases.Is("V13", "it is still there while blocked", File.Exists(blocked) || Directory.Exists(blocked));
        site.State.FreeUpload!();
        site.Clock.NextMinute();
        site.Clock.NextMinute();
        cases.Is("V13", "it is removed later", !File.Exists(blocked) && site.Clock.Waiting == 0, site.Clock.Waiting);
        const string Name = "up-0123456789ABCDEF01234567";
        var left = new[] { (Name, 25, false), (Name[..^1] + "8", 23, true), (Name + "8", 25, true), (Name[..^1] + "x", 25, true), ("up-photos", 25, true), ("my" + Name, 25, true) };
        foreach ((string name, int hours, _) in left)
        {
            string path = Path.Combine(site.Folder, name);
            await File.WriteAllTextAsync(path, "photo", cancellationToken).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(path, site.Clock.GetUtcNow().UtcDateTime.AddHours(-hours));
        }

        await using (var second = new WebServer([], static (_, _) => Task.CompletedTask, site.Settings))
        {
            await second.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach ((string name, int hours, bool stays) in left)
        {
            cases.Is("V13", "left by a killed server: " + name + " " + hours, File.Exists(Path.Combine(site.Folder, name)) == stays);
        }

        cases.Done();
    }

    [GeneratedRegex("not known")]
    private static partial Regex NotKnown();
}
