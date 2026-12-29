using System.Diagnostics;
using System.Text.Json;
using Agni.TestRunner;

namespace AgniWeb.Tests.Access;

internal static class VisitorTests
{
    private const string Data = """{"title":"a","count":3}""";

    private static Site Own => WebSite.Usual with
    {
        Addresses =
        [
            .. WebSite.Usual.Addresses.Where(static address => address.Path != "/echo"),
            WebSite.Usual.Addresses.Single(static address => address.Path == "/echo") with { MostBytes = 1024 * 1024 },
            new("GET", "/who", SiteAddress.Everybody, [], [new("greeting", Field.TextKind, 0, 200, false)], 0),
            new("DELETE", "/hello", "staff", [], [], 0),
            DeclarationRows.View with { Gives = DeclarationRows.View.Takes },
        ],
    };

    [Test]
    private static async Task Only_the_exact_key_of_this_start_opens(CancellationToken cancellationToken)
    {
        string old;
        await using (WebSite before = await WebSite.OpenAsync(cancellationToken, Own))
        {
            old = before.Keys["ann"];
        }

        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        string key = site.Keys["ann"];
        (string What, string[] Lines, int Closed, int Open)[] rows =
        [
            ("right key", [$"Authorization: Bearer {key}"], 200, 200),
            ("no key", [], 401, 200),
            ("empty", ["Authorization:"], 401, 401),
            ("no scheme", [$"Authorization: {key}"], 401, 401),
            ("other scheme", [$"Authorization: Basic {key}"], 401, 401),
            ("scheme in small letters", [$"Authorization: bearer {key}"], 200, 200),
            ("wrong key", [$"Authorization: Bearer {new string('A', 64)}"], 401, 401),
            ("last start", [$"Authorization: Bearer {old}"], 401, 401),
            ("small letters", [$"Authorization: Bearer {key.ToLowerInvariant()}"], 401, 401),
            ("two spaces", [$"Authorization: Bearer  {key}"], 401, 401),
            ("space inside", [$"Authorization: Bearer {key[..32]} {key[32..]}"], 401, 401),
            ("too short", [$"Authorization: Bearer {key[..63]}"], 401, 401),
            ("too long", [$"Authorization: Bearer {key}0"], 401, 401),
            ("twice in one line", [$"Authorization: Bearer {key}, Bearer {key}"], 400, 400),
            ("same key twice", [$"Authorization: Bearer {key}", $"Authorization: Bearer {key}"], 400, 400),
            ("two people", [$"Authorization: Bearer {key}", $"Authorization: Bearer {site.Keys["ben"]}"], 400, 400),
        ];
        foreach ((string what, string[] lines, int closed, int open) in rows)
        {
            string[] change = [.. lines, "Sec-Fetch-Site: same-origin", "Content-Type: application/json", $"Content-Length: {Data.Length}"];
            Check.Equal(closed, (await Raw.SendAsync(site, Raw.Head(site, "POST", "/echo", [.. change, "Connection: close"]) + Data, cancellationToken)).Status, what);
            RawAnswer reading = await Raw.AskAsync(site, "GET", "/hello", cancellationToken, lines);
            Check.Equal((open, open == 401 ? "Bearer" : ""), (reading.Status, reading.Header("WWW-Authenticate")), what + ", open address");
        }

        await using WebSite few = await WebSite.OpenAsync(cancellationToken, Own, "copies = 2\nrequests_per_minute_person = 2\nrequests_per_minute_network = 3");
        foreach (int status in (int[])[200, 200, 429])
        {
            Check.Equal(status, (await Raw.AskAsync(few, "GET", "/hello", cancellationToken, Raw.KeyLine(few, "ann"))).Status, "requests of one person");
        }

        foreach (int status in (int[])[400, 400, 400, 429])
        {
            Check.Equal(status, (await Raw.AskAsync(few, "TRACE", "/hello", cancellationToken)).Status, "requests that are not clear");
        }
    }

    [Test]
    private static async Task Nobody_becomes_somebody_by_saying_so(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        string[] claims = ["X-User: ann", "X-Person: ann", "Person: ann", "X-Forwarded-User: ann", "Remote-User: ann", "X-Role: staff", "X-Checked: true", "Cookie: person=ann; role=staff", "X-Original-URL: /hello", "X-HTTP-Method-Override: GET"];
        foreach (string claim in (string[])["X-Nothing: 1", .. claims])
        {
            Check.Equal(401, (await Raw.AskAsync(site, "GET", "/staff", cancellationToken, claim)).Status, claim);
            Check.Equal(403, (await Raw.AskAsync(site, "GET", "/staff", cancellationToken, claim, Raw.KeyLine(site, "ann"))).Status, claim);
            Check.Contains("\"greeting\":\"\"", (await Raw.AskAsync(site, "GET", "/who", cancellationToken, claim)).Body);
        }

        Check.Equal(200, (await Raw.AskAsync(site, "GET", "/staff", cancellationToken, Raw.KeyLine(site, "sue"))).Status);
        Check.Contains("\"greeting\":\"ann\"", (await Raw.AskAsync(site, "GET", "/who", cancellationToken, Raw.KeyLine(site, "ann"))).Body);
        RawAnswer last = await Raw.AskAsync(site, "GET", "/who", cancellationToken, Raw.KeyLine(site, "ben"));
        Check.Contains("\"greeting\":\"ben\"", last.Body);
        string number = last.Header("X-Request-Number");
        Check.True(number.Length > 0, "the last answer needs a request number");
        long begin = Stopwatch.GetTimestamp();
        IReadOnlyList<JsonElement> log = await site.LogAsync(null, cancellationToken);
        while (!log.Any(row => row.TryGetProperty("request", out var id) && id.GetString() == number))
        {
            Check.True(Stopwatch.GetElapsedTime(begin) < TimeSpan.FromSeconds(7), "the last request was not logged");
            await Task.Delay(25, cancellationToken);
            log = await site.LogAsync(null, cancellationToken);
        }
        Check.SameItems(["", "person 1", "person 2", "person 3"], log.Select(static line => line.GetProperty("who").GetString() ?? "").Distinct().Order(StringComparer.Ordinal));
        string whole = string.Join('\n', log);
        foreach (string secret in (string[])["\"ann\"", "\"ben\"", "\"sue\"", .. site.Keys.Values])
        {
            Check.DoesNotContain(secret, whole);
        }
    }

    [Test]
    private static async Task An_address_has_one_spelling(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        Check.Equal(200, (await Raw.AskAsync(site, "GET", "/hello?a=1", cancellationToken)).Status);
        foreach (string number in new[] { "1", "42", "99" })
        {
            RawAnswer read = await Raw.AskAsync(site, "GET", "/entry/" + number, cancellationToken);
            Check.Equal(200, read.Status);
            Check.Equal("{\"id\":" + number + "}", read.Body);
        }

        foreach (string number in new[] { "0", "100", "-1" })
        {
            Check.Equal(422, (await Raw.AskAsync(site, "GET", "/entry/" + number, cancellationToken)).Status);
        }

        foreach (string suffix in new[] { "", "/", "/01", "/-0", "/+2", "/42/", "/42?id=1", "/42?", "/x", "/{id}", "/9223372036854775808" })
        {
            Check.Equal(404, (await Raw.AskAsync(site, "GET", "/entry" + suffix, cancellationToken)).Status, suffix);
        }

        IReadOnlyList<JsonElement> log = await site.LogAsync(null, cancellationToken);
        Check.True(log.Any(static line => line.GetProperty("address").GetString() == "GET /entry/{id}"), "the address pattern is recorded");
        Check.DoesNotContain("/entry/42", string.Join('\n', log));
        foreach (string target in (string[])["/Hello", "/hello/", "//hello", "/%68ello", "/hell%6F", "/./hello", "/a/../hello", "/hello%2F", "/hello%20", "/hello;a", "/hello%3Fa", "/hello."])
        {
            int status = (await Raw.AskAsync(site, "GET", target, cancellationToken)).Status;
            Check.True(status is 404 or 400, $"{target} was answered with {status}");
        }
    }

    [Test]
    private static async Task Another_method_tells_nothing_about_closed_addresses(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        (string Method, string Path, string? Person, int Status, string Allow)[] rows =
        [
            ("PUT", "/hello", null, 405, "GET, HEAD"),
            ("PUT", "/hello", "ann", 405, "GET, HEAD"),
            ("PUT", "/hello", "sue", 405, "GET, HEAD, DELETE"),
            ("GET", "/echo", null, 404, ""),
            ("GET", "/echo", "ann", 405, "POST"),
            ("PUT", "/staff", null, 404, ""),
            ("PUT", "/staff", "ann", 404, ""),
            ("PUT", "/staff", "sue", 405, "GET, HEAD"),
            ("PUT", "/nowhere", "sue", 404, ""),
            ("get", "/nowhere", null, 400, ""),
            ("HEAD", "/entry/42", null, 200, ""),
            ("PUT", "/entry/42", null, 405, "GET, HEAD"),
            ("HEAD", "/hello", null, 200, ""),
            ("HEAD", "/staff", null, 401, ""),
        ];
        foreach ((string method, string path, string? person, int status, string allow) in rows)
        {
            RawAnswer answer = await Raw.AskAsync(site, method, path, cancellationToken, person is null ? [] : [Raw.KeyLine(site, person)]);
            Check.Equal((status, allow), (answer.Status, answer.Header("Allow")), $"{method} {path} {person}");
            Check.Equal(method == "HEAD", answer.Body.Length == 0, $"{method} {path} body");
        }
    }

    [Test]
    private static async Task The_data_of_a_refused_visitor_is_not_read(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, Own);
        (string Path, string[] Lines, int Status)[] refused =
        [
            ("/echo", [], 401),
            ("/echo", ["Authorization: Bearer wrong"], 401),
            ("/echo", [Raw.KeyLine(site, "ann"), "Origin: http://other.example"], 403),
            ("/nowhere", [Raw.KeyLine(site, "ann")], 404),
        ];
        foreach ((string path, string[] lines, int status) in refused)
        {
            long begin = Stopwatch.GetTimestamp();
            RawAnswer answer = await Raw.SendAsync(site, Raw.Head(site, "POST", path, [.. lines, "Content-Length: 1048576"]), cancellationToken);
            Check.Equal(status, answer.Status, path);
            Check.True(Stopwatch.GetElapsedTime(begin) < TimeSpan.FromSeconds(2), $"{path}: the connection stayed open");
        }

        for (int i = 0; i < 20; i++)
        {
            Check.Equal(401, (await site.SendAsync("POST", "/echo", null, new string('a', 2_000), cancellationToken)).Status, "a visitor who sends a little data");
        }

        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            await Raw.SendAsync(site, Raw.Head(site, "POST", "/echo", Raw.KeyLine(site, "ann"), "Content-Type: application/json", "Content-Length: 10000"), wait.Token);
            Check.Fail("The data of an allowed person was not awaited.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Check.True(wait.IsCancellationRequested, "the wait ended for another reason");
        }
    }
}
