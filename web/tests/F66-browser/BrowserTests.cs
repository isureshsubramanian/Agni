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
        string[] navigation = ["Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document", "Accept: text/html,application/xhtml+xml"];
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
            ("GET", "/agni-account", navigation, 404, "no-store"),
            ("GET", "/agni-account/script", navigation, 404, "no-store"),
            ("GET", "/agni-account/style", navigation, 404, "no-store"),
            ("GET", "/staff", navigation, 401, "no-store"),
            ("PUT", "/hello", [], 405, "no-store"),
            ("OPTIONS", "/hello", ["Origin: http://other.example", "Access-Control-Request-Method: POST"], 400, "no-store"),
            ("POST", "/echo", [ann, "Content-Length: 20000"], 415, "no-store"),
            ("POST", "/echo", [ann, "Content-Type: application/json", "Content-Length: 20000"], 413, "no-store"),
            ("GET", "/end", navigation, 500, "no-store"),
        ];
        foreach ((string method, string path, string[] lines, int status, string cache) in rows)
        {
            RawAnswer answer = await Raw.AskAsync(site, method, path, cancellationToken, lines);
            string what = $"{method} {path} {status}";
            Check.Equal(status, answer.Status, what);
            if (status >= 400 && method != "HEAD")
            {
                Check.Equal("application/problem+json; charset=utf-8", answer.Header("Content-Type"), what);
                JsonElement problem = JsonElement.Parse(answer.Body);
                Check.Equal(status, problem.GetProperty("status").GetInt32(), what);
                Check.True(problem.GetProperty("title").GetString() is { Length: > 0 }, what);
                string number = answer.Header("X-Request-Number");
                Check.Equal(9, number.Length, what);
                Check.Equal(number, problem.GetProperty("request").GetString(), what);
            }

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
        string[] operations =
        [
            "status", "enroll-options", "enroll", "options", "sign-in", "second", "enroll-second",
            "sign-out", "fresh-options", "fresh", "add", "end-all", "end-other",
        ];
        DefaultHttpContext context = new();
        IHttpRequestFeature feature = context.Features.GetRequiredFeature<IHttpRequestFeature>();
        foreach (string operation in operations)
        {
            string path = root + "/" + operation;
            context.Request.Path = path;
            feature.RawTarget = path;
            context.Request.Method = "POST";
            SiteAddress? route = AccountRoutes.Find(context);
            Check.Equal("POST " + path, route?.Name, operation);
            Check.True(AccountRoutes.Own(route), operation);
            context.Request.Method = "GET";
            Check.Equal<SiteAddress?>(null, AccountRoutes.Find(context), path);
            context.Request.Method = "HEAD";
            Check.Equal<SiteAddress?>(null, AccountRoutes.Find(context), path);
        }

        foreach (string path in (string[])[root, root + "/script", root + "/style", root + "/unknown"])
        {
            context.Request.Path = path;
            feature.RawTarget = path;
            foreach (string method in (string[])["GET", "HEAD", "POST"])
            {
                context.Request.Method = method;
                Check.Equal<SiteAddress?>(null, AccountRoutes.Find(context), method + " " + path);
            }
        }
    }
}
