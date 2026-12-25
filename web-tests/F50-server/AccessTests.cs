using Agni.TestRunner;

namespace Agni.Web.Tests.Server;

internal static class AccessTests
{
    [Test]
    private static async Task Access_rules_people_and_keys(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        string ann = site.SignIn("ann");
        string sue = site.SignIn("sue", ["Staff"]);
        foreach ((string what, string address, string cookie, int status) in new[]
        {
            ("nobody", "/me", "", 401),
            ("ann", "/me", ann, 200),
            ("wrong role", "/staff", ann, 403),
            ("staff", "/staff", sue, 200),
            ("broken cookie", "/me", "zz" + ann[2..], 401),
        })
        {
            RawAnswer got = await site.Get(address, cookie.Length == 0 ? "" : ShopSite.Cookie(cookie)).ConfigureAwait(false);
            cases.Is("X2", what, got.Code == status && (status != 200 || what != "ann" || got.Body == "ann"), got);
        }

        RawAnswer twice = await site.Get("/me", "Cookie: __Host-session=" + ann + "; __Host-session=" + ann + "\r\n").ConfigureAwait(false);
        cases.Is("X2", "two session cookies", twice.Code == 401, twice);
        site.People.Change(sue, static person => person with { Roles = [] });
        RawAnswer gone = await site.Get("/staff", ShopSite.Cookie(sue)).ConfigureAwait(false);
        cases.Is("X4", "the role is gone at once", gone.Code == 403, gone);
        DateTimeOffset now = site.Clock.GetUtcNow();
        site.People.AddKey("k1", new ProgramKey("feed", ["Feed"], now.AddDays(1)));
        site.People.AddKey("k2", new ProgramKey("other", ["Other"], now.AddDays(1)));
        site.People.AddKey("k3", new ProgramKey("old", ["Feed"], now.AddDays(-1)));
        var cut = new ProgramKey("cut", ["Feed"], now.AddDays(1));
        site.People.AddKey("k4", cut);
        async Task<int> Key(string address, string key, string method = "PUT", string more = "") =>
            (await site.Raw(RawClient.Request(method, address, (key.Length == 0 ? "" : "Authorization: Bearer " + key + "\r\n") + more), 4000, cancellationToken).ConfigureAwait(false)).Code;
        cases.Is("X5", "the right key", await Key("/stock", "k1").ConfigureAwait(false) == 200);
        cases.Is("X5", "another right", await Key("/stock", "k2").ConfigureAwait(false) == 403);
        cases.Is("X5", "ended", await Key("/stock", "k3").ConfigureAwait(false) == 401);
        cases.Is("X5", "before it is cancelled", await Key("/stock", "k4").ConfigureAwait(false) == 200);
        cut.Cancelled = true;
        cases.Is("X5", "cancelled", await Key("/stock", "k4").ConfigureAwait(false) == 401);
        cases.Is("X5", "a key in the address", await Key("/stock?key=k1", "").ConfigureAwait(false) == 401);
        cases.Is("X5", "a wrong key with a staff cookie", await Key("/stock", "nope", more: ShopSite.Cookie(site.SignIn("max", ["Staff"]))).ConfigureAwait(false) == 401);
        cases.Is("X5", "basic is not a key", (await site.Raw(RawClient.Request("PUT", "/stock", "Authorization: Basic azE=\r\n"), 4000, cancellationToken).ConfigureAwait(false)).Code == 401);
        cases.Is("X6", "a key on a route for people", await Key("/me", "k1", "GET").ConfigureAwait(false) == 401);
        string tom = site.SignIn("tom");
        RawAnswer answer = await site.Post("/fresh", "", ShopSite.Cookie(tom)).ConfigureAwait(false);
        cases.Is("X7", "fresh", answer.Code == 200, answer);
        site.Clock.Advance(TimeSpan.FromMinutes(5.2));
        answer = await site.Post("/fresh", "", ShopSite.Cookie(tom)).ConfigureAwait(false);
        cases.Is("X7", "not fresh", answer.Code == 403 && answer.Text.Contains("needs-fresh-proof", StringComparison.Ordinal), answer);
        answer = await site.Post("/device", "", ShopSite.Cookie(tom)).ConfigureAwait(false);
        cases.Is("X7", "no device", answer.Code == 403 && answer.Text.Contains("needs-device", StringComparison.Ordinal), answer);
        answer = await site.Post("/device", "", ShopSite.Cookie(site.SignIn("dev", device: true))).ConfigureAwait(false);
        cases.Is("X7", "device", answer.Code == 200, answer);
        answer = await site.Raw("POST /private-upload HTTP/1.1\r\nHost: shop.example.com\r\nContent-Type: image/png\r\nContent-Length: 2900000\r\n\r\n", 3000, cancellationToken).ConfigureAwait(false);
        cases.Is("X8", "the body is not awaited", answer.Code == 401 && answer.Milliseconds < 2500, answer.Code + " " + answer.Milliseconds);
        cases.Done();
    }

    [Test]
    private static async Task Sessions_end_after_an_idle_hour_or_a_day(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        string guess = new('A', 64);
        RawAnswer answer = await site.Get("/me", ShopSite.Cookie(guess)).ConfigureAwait(false);
        cases.Is("G8", "a number the server did not make", answer.Code == 401 && !site.People.Knows(guess), answer);
        string idle = site.SignIn("idle");
        site.Clock.Advance(TimeSpan.FromMinutes(61));
        answer = await site.Get("/me", ShopSite.Cookie(idle)).ConfigureAwait(false);
        cases.Is("G10", "one idle hour", answer.Code == 401 && !site.People.Knows(idle), answer);
        string day = site.SignIn("day");
        for (int at = 0; at < 27; at++)
        {
            site.Clock.Advance(TimeSpan.FromMinutes(55));
            answer = await site.Get("/me", ShopSite.Cookie(day)).ConfigureAwait(false);
            if (at == 20)
            {
                cases.Is("G10", "in use after 19 hours", answer.Code == 200, answer);
            }
        }

        cases.Is("G10", "24 hours", answer.Code == 401, answer);
        string left = site.SignIn("left");
        site.People.SignOut(left);
        answer = await site.Get("/me", ShopSite.Cookie(left)).ConfigureAwait(false);
        cases.Is("G10", "signed out", answer.Code == 401, answer);
        string both = site.SignIn("both");
        site.People.Change(both, person =>
        {
            site.People.SignOut(both);
            return person with { Roles = ["Staff"] };
        });
        cases.Is("G10", "a sign-out during a change stays", !site.People.Knows(both));
        for (int at = 0; at < 1000; at++)
        {
            site.SignIn("gone" + at);
        }

        site.Clock.Advance(TimeSpan.FromHours(2));
        site.SignIn("new");
        cases.Is("G11", "ended sessions are swept", site.People.Count == 1, site.People.Count);
        cases.Done();
    }
}
