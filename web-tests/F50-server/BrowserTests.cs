using Agni.TestRunner;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Tests.Server;

internal static class BrowserTests
{
    private const string Fine = "{\"item_id\":1,\"quantity\":2,\"deliver_on\":\"2027-03-01\"}";

    private static readonly string[] s_safe =
    [
        "Strict-Transport-Security: max-age=63072000; includeSubDomains", "X-Content-Type-Options: nosniff", "Referrer-Policy: strict-origin-when-cross-origin",
        "Content-Security-Policy: ", "X-Frame-Options: DENY", "Cross-Origin-Opener-Policy: same-origin", "Cross-Origin-Resource-Policy: ", "Permissions-Policy: ", "Cache-Control: no-store",
    ];

    [Test]
    private static async Task Changes_from_other_sites_are_refused(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        string ann = site.SignIn("ann");
        string With(string headers) => "Cookie: __Host-session=" + ann + "\r\n" + headers;
        foreach (string from in new[] { "cross-site", "same-site" })
        {
            string header = With("Sec-Fetch-Site: " + from + "\r\n");
            RawAnswer answer = await site.Post("/orders", Fine, header).ConfigureAwait(false);
            cases.Is("H1", "json " + from, answer.Code == 403 && answer.Text.Contains("cross-site", StringComparison.Ordinal), answer);
            answer = await site.Post("/form", "email=a%40b.de&message=x", header, "application/x-www-form-urlencoded").ConfigureAwait(false);
            cases.Is("H1", "form " + from, answer.Code == 403, answer);
            answer = await site.Post("/upload", "x", header, "image/png").ConfigureAwait(false);
            cases.Is("H1", "upload " + from, answer.Code == 403, answer);
        }

        RawAnswer picture = await site.Get("/me", With("Sec-Fetch-Site: cross-site\r\nSec-Fetch-Mode: no-cors\r\nSec-Fetch-Dest: image\r\n")).ConfigureAwait(false);
        cases.Is("H1", "a picture from another site has no login", picture.Code == 401, picture);
        RawAnswer opened = await site.Get("/me", With("Sec-Fetch-Site: cross-site\r\nSec-Fetch-Mode: navigate\r\nSec-Fetch-Dest: document\r\n")).ConfigureAwait(false);
        cases.Is("H1", "a link from another site keeps the login", opened.Code == 200 && opened.Body == "ann", opened);
        RawAnswer who = await site.Get("/who", With("Origin: https://evil.example\r\n")).ConfigureAwait(false);
        cases.Is("H1", "a public route does not see the person", who.Code == 200 && who.Body == "nobody", who);
        foreach ((string origin, int status) in new[] { ("https://shop.example.com", 200), ("https://evil.example", 403), ("null", 403), ("http://shop.example.com", 403), ("https://shop.example.com.evil.example", 403), (ShopSite.PartnerSite, 200) })
        {
            RawAnswer answer = await site.Post("/me", "", With("Origin: " + origin + "\r\n")).ConfigureAwait(false);
            cases.Is("H2", origin, answer.Code == status, answer);
        }

        foreach ((string method, int inside) in new[] { ("GET", 200), ("POST", 403) })
        {
            site.Clock.NextMinute();
            for (int at = 0; at < 300; at++)
            {
                HttpContext forged = MemoryRequest.Make(method, method == "GET" ? "/items" : "/me", headers: [("Cookie", "__Host-session=" + ann), ("Sec-Fetch-Site", "cross-site")]);
                await site.Server.HandleAsync(forged).ConfigureAwait(false);
                cases.Is("H9", method + " " + at, forged.Response.StatusCode == inside, forged.Response.StatusCode);
            }

            RawAnswer own = await site.Get("/me", ShopSite.Cookie(ann)).ConfigureAwait(false);
            cases.Is("H9", "300 forged " + method + " do not use up the person's minute", own.Code == 200, own);
            RawAnswer address = await site.Get("/items").ConfigureAwait(false);
            cases.Is("H9", "they count for the address", address.Code == 429, address);
        }

        site.Clock.NextMinute();
        int seen = 0;
        for (int at = 0; at < 301; at++)
        {
            HttpContext link = MemoryRequest.Make("GET", "/me", headers: [("Cookie", "__Host-session=" + ann), ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Dest", "document")]);
            await site.Server.HandleAsync(link).ConfigureAwait(false);
            seen += link.Response.StatusCode == 200 ? 1 : 0;
        }

        RawAnswer still = await site.Get("/me", ShopSite.Cookie(ann)).ConfigureAwait(false);
        cases.Is("H9", "pages opened by another site have their own count", seen == 300 && still.Code == 200, seen + " " + still);
        site.Clock.NextMinute();
        RawAnswer neither = await site.Post("/me", "", With("")).ConfigureAwait(false);
        cases.Is("H3", "neither header", neither.Code == 401, neither);
        RawAnswer listed = await site.Get("/items", "Origin: https://partner.example.com\r\n").ConfigureAwait(false);
        bool shared = listed.Text.Contains("Access-Control-Allow-Origin: https://partner.example.com", StringComparison.Ordinal) && listed.Text.Contains("Vary: Origin", StringComparison.Ordinal)
            && listed.Text.Contains("Access-Control-Allow-Credentials: true", StringComparison.Ordinal);
        cases.Is("H5", "a listed site", shared, listed);
        RawAnswer evil = await site.Get("/items", "Origin: https://evil.example\r\n").ConfigureAwait(false);
        cases.Is("H5", "a site not listed", !evil.Text.Contains("Access-Control", StringComparison.Ordinal), evil);
        RawAnswer leave = await site.Post("/leave", "").ConfigureAwait(false);
        cases.Is("H6", "a redirect inside the site", leave.Code == 303 && leave.Text.Contains("Location: /thanks", StringComparison.Ordinal), leave);
        cases.Done();
    }

    [Test]
    private static async Task Every_answer_has_safe_headers_and_files_one_spelling(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        foreach (string address in new[] { "/items", "/find", "/nowhere", "/fail/divide", "/app/index.html", "/a/%2e%2e/b", "/me", "/status/204", "/status/205", "/status/304", "/failure/204", "/failure/200", "/failure/999" })
        {
            RawAnswer answer = await site.Get(address).ConfigureAwait(false);
            cases.Is("H4", address + " status", !address.StartsWith("/status/", StringComparison.Ordinal) ? !address.StartsWith("/failure/", StringComparison.Ordinal) || answer.Code == 500 : address.EndsWith(answer.Code.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) && answer.Body.Length == 0, answer);
            cases.Is("H4", address, s_safe.All(header => answer.Text.Contains(header, StringComparison.Ordinal)) && !answer.Text.Contains("\r\nServer:", StringComparison.Ordinal), answer);
        }

        RawAnswer busy = await site.Raw(RawClient.Request("OPTIONS", "/items"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("H4", "options", s_safe.All(header => busy.Text.Contains(header, StringComparison.Ordinal)), busy);
        foreach ((string address, int status) in new[] { ("/app/index.html", 200), ("/app/.env", 404), ("/app/later.html", 404), ("/app/INDEX.html", 404), ("/app/index.html/", 404), ("/app/index.html::$DATA", 404), ("/app/index.html.", 404), ("/app/..%2f.env", 400), ("/app", 404) })
        {
            RawAnswer answer = await site.Get(address).ConfigureAwait(false);
            cases.Is("H8", address, answer.Code == status && (status != 200 || (answer.Body == "<p>hello" && answer.Text.Contains("script-src 'self'", StringComparison.Ordinal))), answer);
        }

        RawAnswer file = await site.Raw(RawClient.Request("POST", "/app/index.html", body: "x", type: "text/plain"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("H8", "a file is only read", file.Code == 404, file);
        RawAnswer big = await site.Raw(RawClient.Request("HEAD", "/big"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("F3", "download name", !big.Text.Contains("\r\nX: 1", StringComparison.Ordinal) && big.Text.Contains("attachment; filename*=UTF-8''a%0D%0AX", StringComparison.Ordinal), big);
        cases.Done();
    }
}
