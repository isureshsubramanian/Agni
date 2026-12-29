using System.Security.Cryptography;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Data.Checks;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Tests.Cookies;

internal static class CookieTests
{
    [Test]
    private static Task Cookie_maker_enforces_prefix_alphabet_size_lifetime_and_encryption(CancellationToken cancellationToken)
    {
        TestClock clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        string maxValue = new('a', 3_900);
        string tooLongValue = new('a', 3_980);

        (string What, bool Https, string Name, string Value, CookieSameSite SameSite, TimeSpan? Lifetime, bool Accepted)[] rows =
        [
            ("persistent lax cookie", true, "__Host-session", "abcDEF_09.-", CookieSameSite.Lax, TimeSpan.FromDays(30), true),
            ("session strict cookie", true, "__Host-prefs", "dark_v1.2", CookieSameSite.Strict, null, true),
            ("exact 1 year lifetime", true, "__Host-year", "ok", CookieSameSite.Lax, TimeSpan.FromDays(365), true),
            ("fits within 4000 bytes", true, "__Host-big", maxValue, CookieSameSite.Strict, null, true),
            ("unencrypted response refused", false, "__Host-session", "abc", CookieSameSite.Lax, TimeSpan.FromMinutes(10), false),
            ("missing __Host- prefix", true, "session", "abc", CookieSameSite.Lax, null, false),
            ("__Secure- prefix refused", true, "__Secure-session", "abc", CookieSameSite.Lax, null, false),
            ("lowercase __host- refused", true, "__host-session", "abc", CookieSameSite.Lax, null, false),
            ("empty suffix after __Host-", true, "__Host-", "abc", CookieSameSite.Lax, null, false),
            ("bad name character", true, "__Host-a;b", "abc", CookieSameSite.Lax, null, false),
            ("empty value refused", true, "__Host-session", "", CookieSameSite.Lax, null, false),
            ("semicolon in value", true, "__Host-session", "a;b", CookieSameSite.Lax, null, false),
            ("space in value", true, "__Host-session", "a b", CookieSameSite.Lax, null, false),
            ("quote in value", true, "__Host-session", "a\"b", CookieSameSite.Lax, null, false),
            ("equals in value", true, "__Host-session", "a=b", CookieSameSite.Lax, null, false),
            ("comma in value", true, "__Host-session", "a,b", CookieSameSite.Lax, null, false),
            ("backslash in value", true, "__Host-session", "a\\b", CookieSameSite.Lax, null, false),
            ("crlf in value", true, "__Host-session", "a\r\nb", CookieSameSite.Lax, null, false),
            ("percent in value", true, "__Host-session", "a%20b", CookieSameSite.Lax, null, false),
            ("non-ascii in value", true, "__Host-session", "café", CookieSameSite.Lax, null, false),
            ("exceeds 4000 bytes total", true, "__Host-big", tooLongValue, CookieSameSite.Lax, TimeSpan.FromDays(1), false),
            ("zero lifetime refused", true, "__Host-session", "abc", CookieSameSite.Lax, TimeSpan.Zero, false),
            ("negative lifetime refused", true, "__Host-session", "abc", CookieSameSite.Lax, TimeSpan.FromSeconds(-1), false),
            ("over 1 year refused", true, "__Host-session", "abc", CookieSameSite.Lax, TimeSpan.FromDays(366), false),
            ("invalid SameSite refused", true, "__Host-session", "abc", (CookieSameSite)99, null, false),
        ];

        foreach ((string what, bool https, string name, string value, CookieSameSite sameSite, TimeSpan? lifetime, bool accepted) in rows)
        {
            DefaultHttpContext context = TestContext.Create(https: https);
            bool threw = false;
            try
            {
                CookieMaker.Set(context.Response, name, value, sameSite, lifetime, clock);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                threw = true;
                Check.DoesNotContain(value.Length > 0 ? value : "unused-sentinel", ex.Message);
            }

            Check.Equal(!accepted, threw, what);
            if (accepted)
            {
                string header = context.Response.Headers.SetCookie.ToString();
                Check.True(header.Length <= 4_000, $"{what}: exceeds 4000 bytes");
                Check.Contains($"{name}={value}; Path=/;", header);
                Check.Contains("; Secure; HttpOnly; SameSite=", header);
                Check.DoesNotContain("Domain=", header);
                if (lifetime is not null)
                {
                    Check.Contains("Max-Age=", header);
                    Check.Contains("Expires=", header);
                }
            }
            else
            {
                Check.Equal(0, context.Response.Headers.SetCookie.Count, what);
            }
        }

        DefaultHttpContext deleteContext = TestContext.Create(https: true);
        CookieMaker.Delete(deleteContext.Response, "__Host-session", CookieSameSite.Strict);
        Check.Equal(
            "__Host-session=; Path=/; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Secure; HttpOnly; SameSite=Strict",
            deleteContext.Response.Headers.SetCookie.ToString());

        DefaultHttpContext insecureDelete = TestContext.Create(https: false);
        bool deleteRefused = false;
        try
        {
            CookieMaker.Delete(insecureDelete.Response, "__Host-session");
        }
        catch (InvalidOperationException ex)
        {
            deleteRefused = true;
            Check.Contains("HTTPS", ex.Message);
        }

        Check.True(deleteRefused, "deleting on unencrypted answer must fail");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Cookie_reader_rejects_bad_headers_strictly_without_leaking_values(CancellationToken cancellationToken)
    {
        string fiftyCookies = string.Join("; ", Enumerable.Range(1, 50).Select(static i => $"__Host-c{i}=v{i}"));
        string fiftyOneCookies = string.Join("; ", Enumerable.Range(1, 51).Select(static i => $"__Host-c{i}=v{i}"));
        string exactMaxSingle = "__Host-k=" + new string('a', 4_000 - "__Host-k=".Length);
        string overMaxSingle = "__Host-k=" + new string('a', 4_001 - "__Host-k=".Length);
        string overMaxHeader = string.Join("; ", Enumerable.Range(1, 20).Select(static i => $"__Host-c{i}=" + new string('x', 3_500)));

        (string What, StringValues Header, int ExpectedCount, bool HasReason)[] rows =
        [
            ("no cookie header", default, 0, false),
            ("single valid cookie", new StringValues("__Host-session=secret_val-1.2"), 1, false),
            ("two valid cookies", new StringValues("__Host-a=secret1; __Host-b=secret2"), 2, false),
            ("two valid cookies without space", new StringValues("__Host-a=secret1;__Host-b=secret2"), 2, false),
            ("50 cookies allowed", new StringValues(fiftyCookies), 50, false),
            ("exact 4000-byte cookie allowed", new StringValues(exactMaxSingle), 1, false),
            ("multiple Cookie header lines", new StringValues(["__Host-a=secret1", "__Host-b=secret2"]), 0, true),
            ("empty Cookie header", new StringValues(""), 0, true),
            ("doubled exact name", new StringValues("__Host-a=secret1; __Host-a=secret2"), 0, true),
            ("doubled case-variant name", new StringValues("__Host-a=secret1; __host-a=secret2"), 0, true),
            ("51 cookies rejected", new StringValues(fiftyOneCookies), 0, true),
            ("4001-byte single cookie rejected", new StringValues(overMaxSingle), 0, true),
            ("over 65536-byte total header rejected", new StringValues(overMaxHeader), 0, true),
            ("wrong value alphabet space", new StringValues("__Host-a=secret1 secret2"), 0, true),
            ("wrong value alphabet quotes", new StringValues("__Host-a=\"secret1\""), 0, true),
            ("wrong value alphabet percent", new StringValues("__Host-a=secret1%20"), 0, true),
            ("wrong value alphabet equals", new StringValues("__Host-a=secret1=2"), 0, true),
            ("wrong value alphabet crlf", new StringValues("__Host-a=secret1\r\n"), 0, true),
            ("wrong value alphabet non-ascii", new StringValues("__Host-a=secret1é"), 0, true),
            ("empty value rejected", new StringValues("__Host-a="), 0, true),
            ("missing equals rejected", new StringValues("__Host-a"), 0, true),
            ("wrong name alphabet", new StringValues("__Host-a$b=secret1"), 0, true),
            ("trailing semicolon", new StringValues("__Host-a=secret1;"), 0, true),
            ("leading semicolon", new StringValues(";__Host-a=secret1"), 0, true),
            ("double semicolon", new StringValues("__Host-a=secret1;; __Host-b=secret2"), 0, true),
            ("double space separator", new StringValues("__Host-a=secret1;  __Host-b=secret2"), 0, true),
        ];

        foreach ((string what, StringValues header, int expectedCount, bool hasReason) in rows)
        {
            DefaultHttpContext context = TestContext.Create();
            if (header.Count > 0)
            {
                context.Request.Headers.Cookie = header;
            }

            CookieReadResult result = CookieReader.Read(context.Request);
            Check.Equal(expectedCount, result.Cookies.Count, what);
            Check.Equal(hasReason, result.Reason is not null, what);
            if (result.Reason is not null)
            {
                Check.DoesNotContain("secret1", result.Reason);
                Check.DoesNotContain("secret2", result.Reason);
                Check.DoesNotContain("xxxx", result.Reason);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Protected_values_seal_bind_rotate_and_hide_all_errors(CancellationToken cancellationToken)
    {
        TestClock clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        byte[] key1 = RandomNumberGenerator.GetBytes(ProtectedValues.KeyBytes);
        byte[] key2 = RandomNumberGenerator.GetBytes(ProtectedValues.KeyBytes);
        byte[] key3 = RandomNumberGenerator.GetBytes(ProtectedValues.KeyBytes);

        using ProtectedValues writer = new(key1, null, clock);
        string sealed1 = writer.Protect("__Host-session", "ann:staff", TimeSpan.FromMinutes(15));
        string sealed2 = writer.Protect("__Host-session", "ann:staff", TimeSpan.FromMinutes(15));
        Check.True(CookieAlphabet.IsSafeValue(sealed1), "sealed value must fit cookie safe alphabet");
        Check.True(sealed1 != sealed2, "fresh nonce must produce distinct tokens");
        Check.DoesNotContain("ann:staff", sealed1);
        Check.True(writer.TryUnprotect("__Host-session", sealed1, out string plain1) && plain1 == "ann:staff", "valid roundtrip");

        using ProtectedValues rotated = new(key2, [key1], clock);
        Check.True(rotated.TryUnprotect("__Host-session", sealed1, out string rotatedPlain) && rotatedPlain == "ann:staff", "previous key must decrypt");
        string sealedWithNewKey = rotated.Protect("__Host-session", "ben", TimeSpan.FromMinutes(15));
        Check.True(rotated.TryUnprotect("__Host-session", sealedWithNewKey, out string newPlain) && newPlain == "ben", "new key must decrypt");

        using ProtectedValues retired = new(key3, [key2], clock);

        char flippedLast = sealed1[^1] == 'A' ? 'B' : 'A';
        char flippedMid = sealed1[20] == 'A' ? 'B' : 'A';
        char flippedVersion = sealed1[0] == 'A' ? 'B' : 'A';
        string tamperedTag = sealed1[..^1] + flippedLast;
        string tamperedCipherOrNonce = sealed1[..20] + flippedMid + sealed1[21..];
        string tamperedVersion = flippedVersion + sealed1[1..];

        (string What, ProtectedValues Reader, string CookieName, string? Token, TimeSpan AdvanceBy)[] attacks =
        [
            ("wrong cookie name", writer, "__Host-other", sealed1, TimeSpan.Zero),
            ("tampered tag", writer, "__Host-session", tamperedTag, TimeSpan.Zero),
            ("tampered nonce or ciphertext", writer, "__Host-session", tamperedCipherOrNonce, TimeSpan.Zero),
            ("tampered version", writer, "__Host-session", tamperedVersion, TimeSpan.Zero),
            ("truncated token", writer, "__Host-session", sealed1[..^4], TimeSpan.Zero),
            ("extended token", writer, "__Host-session", sealed1 + "AA", TimeSpan.Zero),
            ("empty token", writer, "__Host-session", "", TimeSpan.Zero),
            ("null token", writer, "__Host-session", null, TimeSpan.Zero),
            ("bad alphabet token", writer, "__Host-session", "not!valid=token", TimeSpan.Zero),
            ("retired key removed", retired, "__Host-session", sealed1, TimeSpan.Zero),
            ("expired at exact end time", writer, "__Host-session", sealed1, TimeSpan.FromMinutes(15)),
            ("expired past end time", writer, "__Host-session", sealed1, TimeSpan.FromMinutes(16)),
        ];

        foreach ((string what, ProtectedValues reader, string cookieName, string? token, TimeSpan advanceBy) in attacks)
        {
            TestClock localClock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
            localClock.Advance(advanceBy);
            using ProtectedValues timedReader = ReferenceEquals(reader, retired)
                ? new(key3, [key2], localClock)
                : new(key1, null, localClock);
            bool ok = timedReader.TryUnprotect(cookieName, token, out string output);
            Check.Equal((false, string.Empty), (ok, output), what);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Form_protection_binds_session_address_time_and_origin(CancellationToken cancellationToken)
    {
        TestClock clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        byte[] key1 = RandomNumberGenerator.GetBytes(FormProtection.KeyBytes);
        byte[] key2 = RandomNumberGenerator.GetBytes(FormProtection.KeyBytes);
        using FormProtection forms1 = new(key1, null, clock);
        using FormProtection forms2 = new(key2, [key1], clock);

        string token = forms1.CreateToken("session-A", "POST /transfer", TimeSpan.FromMinutes(20));
        string boundaryToken = forms1.CreateToken("a|b", "c", TimeSpan.FromMinutes(20));
        Check.True(CookieAlphabet.IsSafeValue(token), "form token must use safe alphabet");
        Check.True(forms1.VerifyToken(token, "session-A", "POST /transfer"), "valid form token");
        Check.True(forms2.VerifyToken(token, "session-A", "POST /transfer"), "rotated key verifies prior token");

        char flipped = token[^1] == 'A' ? 'B' : 'A';
        (string What, string? Token, string? Session, string Address, string? Origin, string? FetchSite, TimeSpan AdvanceBy, bool Allowed)[] rows =
        [
            ("same-origin with valid token", token, "session-A", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.Zero, true),
            ("older browser with Origin only", token, "session-A", "POST /transfer", "https://localhost:5180", null, TimeSpan.Zero, true),
            ("wrong session", token, "session-B", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("missing session", token, "", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("wrong form address", token, "session-A", "POST /delete", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("prefix collision on form address", token, "session-A", "POST /transfer2", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("boundary collision attack", boundaryToken, "a", "b|c", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("expired token", token, "session-A", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.FromMinutes(20), false),
            ("tampered token", token[..^1] + flipped, "session-A", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("missing token", null, "session-A", "POST /transfer", "https://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("plain origin for an encrypted request", token, "session-A", "POST /transfer", "http://localhost:5180", "same-origin", TimeSpan.Zero, false),
            ("other localhost port", token, "session-A", "POST /transfer", "https://localhost:5181", "same-origin", TimeSpan.Zero, false),
            ("cross-site browser even with valid token", token, "session-A", "POST /transfer", "http://other.example", "cross-site", TimeSpan.Zero, false),
            ("browser missing origin and fetch site", token, "session-A", "POST /transfer", null, null, TimeSpan.Zero, false),
        ];

        foreach ((string what, string? givenToken, string? session, string address, string? origin, string? fetchSite, TimeSpan advanceBy, bool allowed) in rows)
        {
            TestClock checkClock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
            checkClock.Advance(advanceBy);
            using FormProtection checker = new(key1, null, checkClock);
            DefaultHttpContext context = TestContext.Create(https: true, method: "POST", port: 5180);
            if (origin is not null)
            {
                context.Request.Headers.Origin = origin;
            }

            if (fetchSite is not null)
            {
                context.Request.Headers["Sec-Fetch-Site"] = fetchSite;
            }

            Refusal? refusal = checker.Judge(context.Request, 5180, givenToken, session, address);
            Check.Equal(allowed, refusal is null, what);
            if (refusal is not null)
            {
                Check.Equal(403, refusal.Status, what);
                if (!string.IsNullOrEmpty(givenToken))
                {
                    Check.DoesNotContain(givenToken, refusal.Detail);
                }

                if (!string.IsNullOrEmpty(session))
                {
                    Check.DoesNotContain(session, refusal.Detail);
                }
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Safe_redirect_blocks_open_redirects_and_chooses_303_or_302(CancellationToken cancellationToken)
    {
        SafeRedirect redirect = new(["https://partner.example", "https://auth.example:8443"]);

        (string What, string? Target, string Method, bool Allowed, int ExpectedStatus)[] rows =
        [
            ("own path after POST gives 303", "/dashboard?tab=1", "POST", true, 303),
            ("own path after PUT gives 303", "/items/42", "PUT", true, 303),
            ("own path after GET gives 302", "/home", "GET", true, 302),
            ("own path after HEAD gives 302", "/home", "HEAD", true, 302),
            ("own path with safe encoded query", "/login?next=%2Fhome", "GET", true, 302),
            ("allowlisted external https origin", "https://partner.example/done?ok=1", "POST", true, 303),
            ("allowlisted external origin with port", "https://auth.example:8443/callback", "GET", true, 302),
            ("protocol-relative host", "//evil.example/a", "GET", false, 400),
            ("triple slash host", "///evil.example/a", "GET", false, 400),
            ("slash backslash host", "/\\evil.example", "GET", false, 400),
            ("leading backslash", "\\evil.example", "GET", false, 400),
            ("backslash in path", "/a\\b", "GET", false, 400),
            ("coded forward slash", "/%2fevil.example", "GET", false, 400),
            ("coded uppercase forward slash", "/%2Fevil.example", "GET", false, 400),
            ("coded backslash", "/%5cevil.example", "GET", false, 400),
            ("coded slash inside path", "/a%2fb", "GET", false, 400),
            ("dot dot traversal", "/../admin", "GET", false, 400),
            ("middle dot dot traversal", "/a/../admin", "GET", false, 400),
            ("coded dot dot traversal", "/a/%2e%2e/admin", "GET", false, 400),
            ("single dot segment", "/./admin", "GET", false, 400),
            ("control char crlf", "/home\r\nSet-Cookie: a=1", "GET", false, 400),
            ("control char null", "/home\0x", "GET", false, 400),
            ("encoded crlf in path", "/home%0d%0aSet-Cookie:a=1", "GET", false, 400),
            ("encoded crlf in query", "/home?a=1%0d%0a", "GET", false, 400),
            ("user part in path", "/@evil.example", "GET", false, 400),
            ("coded user part in path", "/%40evil.example", "GET", false, 400),
            ("user part in external url", "https://partner.example@evil.example/a", "GET", false, 400),
            ("credentials in external url", "https://user:pass@partner.example/a", "GET", false, 400),
            ("http scheme refused", "http://partner.example/a", "GET", false, 400),
            ("javascript scheme refused", "javascript:alert(1)", "GET", false, 400),
            ("data scheme refused", "data:text/html,hi", "GET", false, 400),
            ("file scheme refused", "file:///etc/passwd", "GET", false, 400),
            ("unlisted external site", "https://evil.example/a", "GET", false, 400),
            ("lookalike suffix domain", "https://partner.example.evil.example/a", "GET", false, 400),
            ("subdomain not listed", "https://sub.partner.example/a", "GET", false, 400),
            ("wrong port on listed site", "https://partner.example:8443/a", "GET", false, 400),
            ("relative without leading slash", "evil.example", "GET", false, 400),
            ("empty target", "", "GET", false, 400),
            ("leading space", " /home", "GET", false, 400),
            ("non-ascii path", "/café", "GET", false, 400),
        ];

        foreach ((string what, string? target, string method, bool allowed, int expectedStatus) in rows)
        {
            DefaultHttpContext context = TestContext.Create(https: true, method: method);
            Refusal? refusal = redirect.Apply(context.Response, target);
            Check.Equal(allowed, refusal is null, what);
            if (allowed)
            {
                Check.Equal(expectedStatus, context.Response.StatusCode, what);
                Check.Equal(target, context.Response.Headers.Location.ToString(), what);
            }
            else
            {
                Check.Equal(string.Empty, context.Response.Headers.Location.ToString(), what);
                Check.Equal(400, refusal!.Status, what);
            }
        }

        DefaultHttpContext changeContext = TestContext.Create(https: true, method: "GET");
        Check.True(redirect.AfterChange(changeContext.Response, "/done") is null, "explicit AfterChange");
        Check.Equal(303, changeContext.Response.StatusCode);

        DefaultHttpContext readContext = TestContext.Create(https: true, method: "POST");
        Check.True(redirect.AfterRead(readContext.Response, "/list") is null, "explicit AfterRead");
        Check.Equal(302, readContext.Response.StatusCode);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Sign_out_cleaner_sets_clear_site_data_and_deletes_our_cookies(CancellationToken cancellationToken)
    {
        (string What, bool Https, string[] Names, bool Accepted)[] rows =
        [
            ("deletes distinct cookies and clears site data", true, ["__Host-session", "__Host-prefs", "__Host-session"], true),
            ("clears site data even with empty cookie list", true, [], true),
            ("refuses unencrypted response", false, ["__Host-session"], false),
            ("refuses non-__Host- cookie", true, ["session"], false),
        ];

        foreach ((string what, bool https, string[] names, bool accepted) in rows)
        {
            DefaultHttpContext context = TestContext.Create(https: https);
            bool threw = false;
            try
            {
                SignOutCleaner.Clear(context.Response, names);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                threw = true;
            }

            Check.Equal(!accepted, threw, what);
            if (accepted)
            {
                Check.Equal("\"cookies\", \"storage\", \"cache\"", context.Response.Headers["Clear-Site-Data"].ToString(), what);
                Check.Equal("no-store", context.Response.Headers.CacheControl.ToString(), what);
                Check.Equal(names.Distinct().Count(), context.Response.Headers.SetCookie.Count, what);
                foreach (string? setCookie in context.Response.Headers.SetCookie)
                {
                    Check.True(setCookie is not null, what);
                    Check.Contains("; Path=/; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Secure; HttpOnly; SameSite=Lax", setCookie!);
                    Check.DoesNotContain("Domain=", setCookie!);
                }
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Sessions_keep_only_sha256_fingerprints_enforce_limits_and_expire(CancellationToken cancellationToken)
    {
        TestClock clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        InMemorySessionStore store = new(clock);
        SessionTokens sessions = new(store, TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), clock);

        SessionView[] page = [new(1, true), new(2, false, "another")];
        byte[] message = JsonSerializer.SerializeToUtf8Bytes(new AccountResult(true) { Sessions = page }, AccountJson.Default.AccountResult);
        AccountResult? received = JsonSerializer.Deserialize(message, AccountJson.Default.AccountResult);
        Check.True(received?.Sessions?.SequenceEqual(page) == true, "both current and other sessions survive the private channel");

        NewSession first = await sessions.CreateAsync("ann", cancellationToken);
        Check.True(CookieAlphabet.IsSafeValue(first.Token), "session token uses safe alphabet");
        Check.Equal(43, first.Token.Length);
        Check.Equal(32, first.Info.Fingerprint.Length);
        Check.True(!first.Info.Fingerprint.AsSpan().SequenceEqual(System.Text.Encoding.ASCII.GetBytes(first.Token).AsSpan(0, 32)), "store keeps SHA-256, not raw token");
        Check.True(await sessions.FindAsync(first.Token, cancellationToken) is not null, "fresh session is found");

        (string What, string? Token, bool Found)[] badTokens =
        [
            ("null token", null, false),
            ("empty token", "", false),
            ("short token", first.Token[..^1], false),
            ("long token", first.Token + "A", false),
            ("non-base64url token", new string('!', 43), false),
            ("unknown valid-looking token", (await sessions.CreateAsync("temp", cancellationToken)).Token[..^1] + (first.Token[^1] == 'A' ? 'B' : 'A'), false),
        ];
        foreach ((string what, string? token, bool found) in badTokens)
        {
            Check.Equal(found, await sessions.FindAsync(token, cancellationToken) is not null, what);
        }

        clock.Advance(TimeSpan.FromMinutes(20));
        SessionInfo? refreshed = await sessions.FindAsync(first.Token, cancellationToken);
        Check.True(refreshed is not null, "active session slides idle timer");

        clock.Advance(TimeSpan.FromMinutes(20));
        Check.True(await sessions.FindAsync(first.Token, cancellationToken) is not null, "slid session survives past original 30m idle");

        clock.Advance(TimeSpan.FromMinutes(30));
        Check.True(await sessions.FindAsync(first.Token, cancellationToken) is null, "idle timeout ends unused session");

        NewSession capped = await sessions.CreateAsync("ben", cancellationToken);
        for (int step = 0; step < 5; step++)
        {
            clock.Advance(TimeSpan.FromMinutes(25));
            bool alive = await sessions.FindAsync(capped.Token, cancellationToken) is not null;
            Check.Equal(step < 4, alive, $"longest life step {step}");
        }

        List<NewSession> many = [];
        for (int i = 0; i < 11; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            many.Add(await sessions.CreateAsync("ann", cancellationToken));
        }

        IReadOnlyList<SessionInfo> annList = await sessions.ListOfPersonAsync("ann", cancellationToken);
        Check.Equal(10, annList.Count);
        Check.True(await sessions.FindAsync(many[0].Token, cancellationToken) is null, "11th session ends the oldest session");
        Check.True(await sessions.FindAsync(many[1].Token, cancellationToken) is not null, "2nd session remains active");
        Check.True(await sessions.FindAsync(many[10].Token, cancellationToken) is not null, "newest session remains active");

        NewSession sueSession = await sessions.CreateAsync("sue", cancellationToken);
        Check.True(await sessions.EndAsync(many[10].Token, cancellationToken), "end single session");
        Check.True(await sessions.FindAsync(many[10].Token, cancellationToken) is null, "ended session is gone");
        Check.Equal(9, (await sessions.ListOfPersonAsync("ann", cancellationToken)).Count);

        int endedAll = await sessions.EndAllOfPersonAsync("ann", cancellationToken);
        Check.Equal(9, endedAll);
        Check.Equal(0, (await sessions.ListOfPersonAsync("ann", cancellationToken)).Count);
        Check.True(await sessions.FindAsync(sueSession.Token, cancellationToken) is not null, "ending ann does not affect sue");

        SessionInfo valid = sueSession.Info with { Person = "17" };
        foreach (RowProvider provider in Enum.GetValues<RowProvider>())
        {
            IReadOnlyDictionary<string, string> commands = DatabaseSessionStore.Commands(provider);
            Check.SameItems(["session-prune", "session-lock", "session-evict", "session-put", "session-find",
                "session-end", "session-end-all", "session-list"], commands.Keys, provider.ToString());
            foreach (string statement in commands.Values)
            {
                Check.Contains(provider == RowProvider.Postgres ? "$1" : "@p1", statement);
                Check.DoesNotContain(provider == RowProvider.Postgres ? "@p" : "$", statement);
                Check.DoesNotContain("token", statement);
            }

            Check.Contains("enabled = 1", commands["session-lock"]);
            Check.Contains("enabled = 1", commands["session-find"]);
            Check.Contains(provider == RowProvider.SqlServer ? "output inserted." : "returning ", commands["session-find"]);
            Check.Contains(provider == RowProvider.SqlServer ? "top (10)" : "limit 10", commands["session-prune"]);

            Check.Contains("needs_two = agni_sessions.paired", commands["session-find"]);
            string engine = provider.ToString();
            OpenDataConnectionAsync unavailable = static (_, _) => throw new CheckFailedException("Unconfirmed operator action reached the database.");
            var expected = ReviewedRecoveryService.ProposedCommands(engine);
            var recovery = ReviewedRecoveryService.Open(engine, expected, unavailable) ?? throw new CheckFailedException("Closed operator service.");
            Dictionary<string, string> changed = new(expected, StringComparer.Ordinal) { ["witness-pair"] = "select 1" };
            Check.True(ReviewedRecoveryService.Open(engine, changed, unavailable) is null, "changed operator command refused");
            Check.True(await recovery.BeginAsync(17, false, cancellationToken) is null, "check in person before starting");
            Check.True(await recovery.HandoverAsync(17, Guid.NewGuid().ToString("N"), false, cancellationToken) is null, "check in person at handover");
            Check.True(!await recovery.WitnessPairAsync(17, 1, 2, false, cancellationToken), "witness required");
            Check.True(!await recovery.WitnessPairAsync(17, 1, 1, true, cancellationToken), "two physical devices required");

            DatabaseSessionStore database = new(provider, static (_, _) =>
                throw new CheckFailedException("Invalid session input reached the database."), clock);
            (string What, Func<CancellationToken, Task> Run)[] refusals =
            [
                ("non-numeric account", stop => database.PutAsync(sueSession.Info, stop)),
                ("leading zero", stop => database.PutAsync(valid with { Person = "017" }, stop)),
                ("zero account", stop => database.ListOfPersonAsync("0", stop)),
                ("negative account", stop => database.EndAllOfPersonAsync("-1", stop)),
                ("sign", stop => database.ListOfPersonAsync("+17", stop)),
                ("overflow", stop => database.EndAllOfPersonAsync("9223372036854775808", stop)),
                ("short fingerprint", stop => database.FindAsync(new byte[31], stop)),
                ("long fingerprint", stop => database.EndAsync(new byte[33], stop)),
                ("absent fingerprint", stop => database.PutAsync(valid with { Fingerprint = [] }, stop)),
                ("inconsistent idle timeout", stop => database.PutAsync(valid with { IdleTimeout = TimeSpan.Zero }, stop)),
                ("already refreshed", stop => database.PutAsync(valid with { LastSeenAt = valid.CreatedAt.AddMilliseconds(1) }, stop)),
                ("idle beyond absolute", stop => database.PutAsync(valid with { AbsoluteExpiresAt = valid.CreatedAt }, stop)),
                ("excessive lifetime", stop => database.PutAsync(valid with { AbsoluteExpiresAt = valid.CreatedAt.AddDays(366) }, stop)),
                ("expired", stop => database.PutAsync(first.Info with { Person = "17" }, stop)),
            ];
            foreach ((string what, Func<CancellationToken, Task> run) in refusals)
            {
                try
                {
                    await run(cancellationToken);
                    Check.Fail(what);
                }
                catch (InvalidDataException error)
                {
                    Check.DoesNotContain(sueSession.Token, error.Message);
                }
            }
        }
    }
}
