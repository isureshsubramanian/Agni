using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Front;
using AgniWeb.Tests.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Tests.Browser;

internal static class BrowserTests
{
    private const string Data = """{"title":"a","count":3}""";

    private static readonly Dictionary<string, string> Always = new()
    {
        ["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
        ["X-Content-Type-Options"] = "nosniff",
        ["Referrer-Policy"] = "no-referrer",
        ["Cross-Origin-Resource-Policy"] = "same-origin",
        ["Cross-Origin-Opener-Policy"] = "same-origin",
    };

    private static Site Own => WebSite.Usual with
    {
        Addresses =
        [
            .. WebSite.Usual.Addresses,
            new("POST", "/hello", SiteAddress.Everybody, [], [], 0),
            new("GET", "/who", SiteAddress.Everybody, [], [new("greeting", Field.TextKind, 0, 200, true)], 0),
        ],
    };

    [Test]
    private static async Task A_change_comes_only_from_our_own_page_or_a_program_with_a_key(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        int port = site.Port;
        (string What, string[] Lines, bool Accepted)[] rows =
        [
            ("a program with a key", [], true),
            ("own page", [$"Origin: http://localhost:{port}", "Sec-Fetch-Site: same-origin"], true),
            ("own page of an older browser", [$"Origin: http://localhost:{port}"], true),
            ("own page by number", [$"Host: 127.0.0.1:{port}", $"Origin: http://127.0.0.1:{port}"], true),
            ("own page by long number", [$"Host: [::1]:{port}", $"Origin: http://[::1]:{port}"], true),
            ("opened by the person", ["Sec-Fetch-Site: none"], true),
            ("another website", ["Origin: http://other.example", "Sec-Fetch-Site: cross-site"], false),
            ("another website without origin", ["Sec-Fetch-Site: cross-site"], false),
            ("another program on this computer", ["Sec-Fetch-Site: same-site"], false),
            ("site and origin disagree", [$"Origin: http://localhost:{port}", "Sec-Fetch-Site: cross-site"], false),
            ("origin and site disagree", ["Origin: http://other.example", "Sec-Fetch-Site: same-origin"], false),
            ("empty site", ["Sec-Fetch-Site:"], false),
            ("doubled site", ["Sec-Fetch-Site: same-origin", "Sec-Fetch-Site: same-origin"], false),
            ("empty origin", ["Origin:"], false),
            ("null origin", ["Origin: null"], false),
            ("doubled origin", [$"Origin: http://localhost:{port}", $"Origin: http://localhost:{port}"], false),
            ("two origins in one line", [$"Origin: http://localhost:{port} http://localhost:{port}"], false),
            ("begins like ours", [$"Origin: http://localhost:{port}.other.example"], false),
            ("name begins like ours", [$"Origin: http://localhost.other.example:{port}"], false),
            ("other port", [$"Origin: http://localhost:{(port == 1 ? 2 : port - 1)}"], false),
            ("no port", ["Origin: http://localhost"], false),
            ("encrypted", [$"Origin: https://localhost:{port}"], false),
            ("end slash", [$"Origin: http://localhost:{port}/"], false),
            ("capital letters", [$"Origin: http://LOCALHOST:{port}"], false),
            ("does not fit the host", [$"Origin: http://127.0.0.1:{port}"], false),
        ];
        foreach ((string what, string[] lines, bool accepted) in rows)
        {
            string head = Raw.Head(site, "POST", "/echo", [.. lines, Raw.KeyLine(site, "ann"), "Content-Type: application/json", $"Content-Length: {Data.Length}", "Connection: close"]);
            Check.Equal(accepted ? 200 : what == "doubled origin" ? 400 : 403, (await Raw.SendAsync(site, head + Data, cancellationToken)).Status, what);
        }

        DefaultHttpContext renamed = new();
        renamed.Request.Method = "POST";
        renamed.Request.Headers.Host = "other.example:5180";
        renamed.Request.Headers.Origin = "http://other.example:5180";
        renamed.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        Check.Equal(403, BrowserProtection.JudgeOrigin(renamed.Request, 5180)?.Status, "a foreign name that leads to this computer");
        Check.Equal(403, (await Raw.AskAsync(site, "POST", "/hello", cancellationToken, "Content-Length: 0")).Status, "no key, no origin");
        Check.True((await site.LogAsync("WEB-0700", cancellationToken)).Count >= 5, "Changes from another website must be in the log.");
    }

    [Test]
    private static async Task Another_website_cannot_read_in_the_background(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        (string[] Lines, int Status)[] rows =
        [
            ([], 200),
            (["Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: cors"], 200),
            (["Sec-Fetch-Site: none", "Sec-Fetch-Mode: navigate"], 200),
            (["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: navigate"], 200),
            (["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: cors"], 403),
            (["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: no-cors"], 403),
            (["Sec-Fetch-Site: cross-site"], 403),
            (["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Mode: navigate"], 403),
            (["Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: cors"], 403),
            (["Sec-Fetch-Site: strange", "Sec-Fetch-Mode: cors"], 403),
        ];
        foreach ((string[] lines, int status) in rows)
        {
            foreach (string method in (string[])["GET", "HEAD"])
            {
                Check.Equal(status, (await Raw.AskAsync(site, method, "/hello", cancellationToken, lines)).Status, method + " " + string.Join(", ", lines));
            }
        }
    }

    [Test]
    private static async Task Every_answer_carries_the_protection(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        string ann = Raw.KeyLine(site, "ann");
        (string Method, string Path, string[] Lines, int Status, string Cache)[] rows =
        [
            ("GET", "/hello", [], 200, ""),
            ("HEAD", "/hello", [], 200, ""),
            ("GET", "/hello", [ann], 200, "no-store"),
            ("GET", "/who", [], 200, "no-store"),
            ("GET", "/staff", [Raw.KeyLine(site, "sue")], 200, "no-store"),
            ("HEAD", "/staff", [Raw.KeyLine(site, "sue")], 200, "no-store"),
            ("GET", "/staff", [], 401, "no-store"),
            ("HEAD", "/staff", [], 401, "no-store"),
            ("GET", "/hello", ["Authorization: Bearer wrong"], 401, "no-store"),
            ("GET", "/staff", [ann], 403, "no-store"),
            ("GET", "/hello", ["Sec-Fetch-Site: cross-site", "Origin: http://other.example"], 403, "no-store"),
            ("GET", "/nowhere", [], 404, "no-store"),
            ("HEAD", "/nowhere", [], 404, "no-store"),
            ("PUT", "/hello", [], 405, "no-store"),
            ("OPTIONS", "/hello", ["Origin: http://other.example", "Access-Control-Request-Method: POST"], 400, "no-store"),
            ("POST", "/echo", [ann, "Content-Length: 20000"], 415, "no-store"),
            ("POST", "/echo", [ann, "Content-Type: application/json", "Content-Length: 20000"], 413, "no-store"),
            ("GET", "/end", [], 500, "no-store"),
        ];
        foreach ((string method, string path, string[] lines, int status, string cache) in rows)
        {
            RawAnswer answer = await Raw.AskAsync(site, method, path, cancellationToken, lines);
            string what = $"{method} {path} {status}";
            Check.Equal(status, answer.Status, what);
            foreach ((string name, string value) in Always)
            {
                Check.Equal(value, answer.Header(name), what + " " + name);
            }

            Check.Equal(29, answer.Header("Permissions-Policy").Split(", ").Count(static feature => feature.EndsWith("=()", StringComparison.Ordinal)), what + " switched-off features");
            Check.Contains("camera=()", answer.Header("Permissions-Policy"));
            Check.Contains("geolocation=()", answer.Header("Permissions-Policy"));
            string[] features = [.. answer.Header("Permissions-Policy").Split(", ").Select(static feature => feature[..^3])];
            Check.SameItems("accelerometer autoplay bluetooth camera clipboard-read clipboard-write display-capture encrypted-media fullscreen gamepad geolocation gyroscope hid idle-detection local-fonts magnetometer microphone midi payment picture-in-picture publickey-credentials-create publickey-credentials-get screen-wake-lock serial storage-access usb web-share window-management xr-spatial-tracking".Split(' '), features, what);
            Check.Equal(cache, answer.Header("Cache-Control"), what + " Cache-Control");
            Check.True(!answer.Headers.Any(static one => one.Name.StartsWith("Access-Control", StringComparison.OrdinalIgnoreCase)), what + " Access-Control");
        }
    }

    [Test]
    private static async Task Script_text_comes_back_as_plain_data(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        const string Script = "<script>alert(1)</script>";
        string data = $$"""{"title":"{{Script}}","count":3}""";
        string head = Raw.Head(site, "POST", "/echo", Raw.KeyLine(site, "ann"), "Content-Type: application/json", $"Content-Length: {data.Length}", "Connection: close");
        RawAnswer answer = await Raw.SendAsync(site, head + data, cancellationToken);
        Check.Equal((200, "application/json; charset=utf-8", "nosniff"), (answer.Status, answer.Header("Content-Type"), answer.Header("X-Content-Type-Options")));
        Check.Equal(Script, JsonElement.Parse(answer.Body).GetProperty("title").GetString());
        RawAnswer failure = await Raw.AskAsync(site, "GET", "/" + Script, cancellationToken);
        Check.Equal((404, "application/problem+json; charset=utf-8"), (failure.Status, failure.Header("Content-Type")));
        Check.DoesNotContain("script", failure.Body);

        const string root = "/agni-account";
        const string number = "2345-ABCD";
        const string wildcard = "*" + "/" + "*";
        DefaultHttpContext context = new();
        HttpRequest request = context.Request;
        request.Scheme = "https";
        request.Headers.Host = "localhost:4443";
        request.Headers["X-Request-Number"] = "ZZZZ-9999";
        (string Method, string Path, string Mode, string Destination, string Accept, bool Html)[] rows =
        [
            ("POST", root, "navigate", "document", "text/html", false),
            ("POST", root + "/sign-in", "navigate", "document", "text/html", false),
            ("GET", root + "/script", "navigate", "document", "text/html", false),
            ("GET", root + "/style", "navigate", "document", "text/html", false),
            ("GET", "/hello", "navigate", "document", "text/html", false),
            ("GET", root, "cors", "document", "text/html", false),
            ("GET", root, "navigate", "iframe", "text/html", false),
            ("GET", root, "navigate", "document", "application/json", false),
            ("GET", root, "navigate", "document", "text/html;q=0," + wildcard, false),
            ("GET", root, "navigate", "document", "text/html,application/xhtml+xml," + wildcard + ";q=0.8", true),
        ];
        foreach ((string method, string path, string mode, string destination, string accept, bool html) in rows)
        {
            request.Method = method;
            request.Path = path;
            context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
            request.Headers["Sec-Fetch-Mode"] = mode;
            request.Headers["Sec-Fetch-Dest"] = destination;
            request.Headers.Accept = accept;
            Check.Equal(html, AccountErrors.Page(context, true, 4443, 503, number) is not null, method + " " + path);
        }

        foreach (int status in (int[])[400, 403, 404, 429, 503])
        {
            string page = AccountErrors.Page(context, true, 4443, status, number) ?? "";
            Check.Contains("<h1>Account page unavailable</h1>", page);
            Check.Contains("Reference number " + number, page);
            Check.DoesNotContain("ZZZZ-9999", page);
            Check.DoesNotContain("<script", page);
        }

        foreach (string invalid in (string[])[Script, "2ABC-DEF0", "2345-abcd", "2345 ABCD", "2345-ABCDE"])
        {
            string page = AccountErrors.Page(context, true, 4443, 500, invalid) ?? "";
            Check.Contains("<main>", page);
            Check.DoesNotContain("Reference number", page);
            Check.DoesNotContain(invalid, page);
        }

        Check.True(AccountErrors.Page(context, false, 4443, 503, number) is null, "accounts disabled");
        Check.True(AccountErrors.Page(context, true, 4444, 503, number) is null, "different host port");
        request.Scheme = "http";
        Check.True(AccountErrors.Page(context, true, 4443, 503, number) is null, "unencrypted");
    }
}
