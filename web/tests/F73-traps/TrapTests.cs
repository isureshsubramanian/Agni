using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Reader;
using AgniWeb.Front;
using AgniWeb.Tool;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Tests.Traps;

internal static class TrapTests
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Test]
    private static async Task Command_creates_lists_and_removes_traps_without_keeping_keys(CancellationToken cancellationToken)
    {
        using Place place = new();
        (int emptyCode, string emptyOut, string emptyErr) = await RunToolAsync(place.Folder, ["trap"], cancellationToken);
        Check.Equal((0, ""), (emptyCode, emptyErr));
        Check.Contains("No trap keys are saved in this folder.", emptyOut);
        Check.Contains("It is not certain that your website starts from this folder.", emptyOut);

        (int addCode, string addOut, string addErr) = await RunToolAsync(place.Folder, ["trap", "old backup"], cancellationToken);
        Check.Equal((0, ""), (addCode, addErr));
        string key1 = ExtractKey(addOut, "old backup");
        Check.Equal(1, CountOccurrences(addOut, key1), "key must appear once on stdout");
        Check.Contains("hide", addOut.ToLowerInvariant());

        string trapsPath = Path.Combine(place.Folder, TrapFile.FileName);
        Check.True(File.Exists(trapsPath), "web.traps must be created");
        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(PrivateFile, File.GetUnixFileMode(trapsPath));
        }
        else
        {
            using FileStream checkedStream = LogFile.OpenRead(trapsPath);
            Check.True(checkedStream.Length > 0, "web.traps must be readable by owner");
        }

        string stored = await File.ReadAllTextAsync(trapsPath, cancellationToken);
        Check.DoesNotContain(key1, stored);
        Check.Contains(Sha256Hex(key1), stored);

        (int add2Code, string add2Out, _) = await RunToolAsync(place.Folder, ["trap", "env file"], cancellationToken);
        Check.Equal(0, add2Code);
        string key2 = ExtractKey(add2Out, "env file");
        Check.True(key1 != key2, "each trap key must be distinct");

        (int listCode, string listOut, string listErr) = await RunToolAsync(place.Folder, ["trap"], cancellationToken);
        Check.Equal((0, ""), (listCode, listErr));
        Check.Contains("old backup", listOut);
        Check.Contains("env file", listOut);
        Check.DoesNotContain(key1, listOut);
        Check.DoesNotContain(key2, listOut);
        Check.DoesNotContain(Sha256Hex(key1), listOut);
        Check.DoesNotContain(Sha256Hex(key2), listOut);

        (int rmCode, string rmOut, string rmErr) = await RunToolAsync(place.Folder, ["trap", "remove", "old backup"], cancellationToken);
        Check.Equal((0, ""), (rmCode, rmErr));
        Check.Contains("old backup", rmOut);

        (int listAfterCode, string listAfterOut, _) = await RunToolAsync(place.Folder, ["trap"], cancellationToken);
        Check.Equal(0, listAfterCode);
        Check.DoesNotContain("old backup", listAfterOut);
        Check.Contains("env file", listAfterOut);

        (string[] Args, int Code, string ExpectedError)[] invalid =
        [
            (["trap", "remove"], 2, "Give the name"),
            (["trap", "remove", "missing"], 1, "no trap named"),
            (["trap", "env file"], 1, "already exists"),
            (["trap", "ENV FILE"], 1, "already exists"),
            (["trap", ""], 2, "is empty"),
            (["trap", "   "], 2, "is empty"),
            (["trap", " padded "], 2, "spaces at its ends"),
            (["trap", new string('a', 101)], 2, "too long"),
            (["trap", "bad\u200Bname"], 2, "cannot be seen"),
            (["trap", "extra", "arg"], 2, "Usage:"),
        ];
        foreach ((string[] args, int code, string expected) in invalid)
        {
            (int gotCode, string gotOut, string gotErr) = await RunCommandAsync(place.Folder, args, cancellationToken);
            Check.Equal((code, ""), (gotCode, gotOut), string.Join(' ', args));
            Check.Contains(expected, gotErr);
        }

        using Place full = new();
        TrapEntry[] hundred = [.. Enumerable.Range(1, TrapFile.MostTraps).Select(static i =>
            new TrapEntry($"trap-{i}", DateTimeOffset.UtcNow, Sha256Hex(new string((char)('A' + (i % 26)), 62) + i.ToString("00", CultureInfo.InvariantCulture))))];
        TrapFile.Write(full.Folder, hundred);
        (int overCode, _, string overErr) = await RunCommandAsync(full.Folder, ["trap", "one-too-many"], cancellationToken);
        Check.Equal(1, overCode);
        Check.Contains("100 traps", overErr);
    }

    [Test]
    private static async Task Damaged_or_shared_trap_file_stops_the_website_and_command(CancellationToken cancellationToken)
    {
        string validFp = Sha256Hex(new string('A', 64));
        string validFp2 = Sha256Hex(new string('B', 64));
        string hundredAndOne = JsonSerializer.Serialize(
            Enumerable.Range(1, 101).Select(static i => new TrapEntry($"t{i}", DateTimeOffset.UtcNow, Sha256Hex($"{i:00}" + new string('C', 62)))).ToArray(),
            TrapJson.Default.TrapEntryArray);

        (string Name, Action<string> Setup, string Expected)[] bad =
        [
            ("empty", f => WritePrivateBytes(f, []), "empty"),
            ("not json", f => WritePrivateText(f, "not json"), "damaged"),
            ("null json", f => WritePrivateText(f, "null"), "damaged"),
            ("object", f => WritePrivateText(f, "{}"), "damaged"),
            ("extra property", f => WritePrivateText(f, $$"""[{"name":"a","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp}}","extra":1}]"""), "damaged"),
            ("missing field", f => WritePrivateText(f, """[{"name":"a","created":"2026-12-28T00:00:00Z"}]"""), "damaged"),
            ("short fingerprint", f => WritePrivateText(f, """[{"name":"a","created":"2026-12-28T00:00:00Z","fingerprint":"ABCD"}]"""), "fingerprint is invalid"),
            ("lowercase fingerprint", f => WritePrivateText(f, $$"""[{"name":"a","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp.ToLowerInvariant()}}"}]"""), "fingerprint is invalid"),
            ("empty name", f => WritePrivateText(f, $$"""[{"name":"","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp}}"}]"""), "is empty"),
            ("duplicate name", f => WritePrivateText(f, $$"""[{"name":"a","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp}}"},{"name":"A","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp2}}"}]"""), "more than once"),
            ("duplicate fingerprint", f => WritePrivateText(f, $$"""[{"name":"a","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp}}"},{"name":"b","created":"2026-12-28T00:00:00Z","fingerprint":"{{validFp}}"}]"""), "share a fingerprint"),
            ("101 traps", f => WritePrivateText(f, hundredAndOne), "more than 100 traps"),
            ("too large", f => WritePrivateBytes(f, Encoding.UTF8.GetBytes("[" + new string(' ', 70_000) + "]")), "too large"),
            ("invalid utf8", f => WritePrivateBytes(f, [0xFF, 0xFE, 0xFD]), "damaged"),
            ("directory", f => Directory.CreateDirectory(Path.Combine(f, TrapFile.FileName)), "folder"),
            ("open rights", MakeShared, OperatingSystem.IsWindows() ? "icacls" : "chmod 600"),
            ("dangling symlink", MakeDanglingLink, OperatingSystem.IsWindows() ? "icacls" : "must not be links"),
        ];

        foreach ((string name, Action<string> setup, string expected) in bad)
        {
            using Place place = new();
            setup(place.Folder);
            (int exit, string screen) = await TrapSite.RefusedAsync(place.Folder, cancellationToken);
            Check.Equal(1, exit, name);
            Check.Contains(expected, screen);
            Check.DoesNotContain("website is running", screen);

            foreach (string[] args in new string[][] { ["trap"], ["trap", "other"], ["trap", "remove", "a"] })
            {
                (int cmdCode, _, string cmdErr) = await RunCommandAsync(place.Folder, args, cancellationToken);
                Check.Equal(1, cmdCode, $"{name}: {string.Join(' ', args)}");
                Check.Contains(expected, cmdErr);
            }
        }

        using Place emptyArray = new();
        WritePrivateText(emptyArray.Folder, "[]");
        await using (TrapSite okEmpty = await TrapSite.OpenAsync(emptyArray.Folder, cancellationToken))
        {
            Check.Equal(200, (int)(await okEmpty.Client.GetAsync("/hello", cancellationToken)).StatusCode);
        }

        using Place maxAllowed = new();
        TrapFile.Write(maxAllowed.Folder, [.. Enumerable.Range(1, TrapFile.MostTraps).Select(static i =>
            new TrapEntry($"trap-{i}", DateTimeOffset.UtcNow, Sha256Hex(new string((char)('A' + (i % 26)), 62) + i.ToString("00", CultureInfo.InvariantCulture))))]);
        await using TrapSite okMax = await TrapSite.OpenAsync(maxAllowed.Folder, cancellationToken);
        Check.Equal(200, (int)(await okMax.Client.GetAsync("/hello", cancellationToken)).StatusCode);
    }

    [Test]
    private static async Task Trap_key_answers_like_any_wrong_key_and_logs_alarm_every_time(CancellationToken cancellationToken)
    {
        using Place place = new();
        await File.WriteAllTextAsync(Path.Combine(place.Folder, "web.traps.lock"), "", cancellationToken);
        string trapKey = await CreateTrapAsync(place.Folder, "old backup", cancellationToken);
        string wrongKey = new('F', 64);

        await using TrapSite site = await TrapSite.OpenAsync(place.Folder, cancellationToken);
        (string Method, string Path, string? Body, string ExpectedAddress)[] rows =
        [
            ("GET", "/hello", null, "GET /hello"),
            ("GET", "/staff", null, "GET /staff"),
            ("POST", "/echo", """{"title":"a","count":1}""", "POST /echo"),
            ("GET", "/missing", null, ""),
            ("PUT", "/hello", null, ""),
        ];

        foreach ((string method, string path, string? body, string expectedAddress) in rows)
        {
            RawReply wrong = await site.SendRawAsync(method, path, wrongKey, body, cancellationToken);
            RawReply trap = await site.SendRawAsync(method, path, trapKey, body, cancellationToken);
            Check.Equal((401, wrong.Status), (trap.Status, trap.Status), $"{method} {path}");
            Check.Equal(HeadersWithoutRequestNumber(wrong), HeadersWithoutRequestNumber(trap), $"{method} {path} headers");
            using JsonDocument wrongJson = JsonDocument.Parse(wrong.Body);
            using JsonDocument trapJson = JsonDocument.Parse(trap.Body);
            Check.Equal(wrongJson.RootElement.GetProperty("status").GetInt32(), trapJson.RootElement.GetProperty("status").GetInt32());
            Check.Equal(wrongJson.RootElement.GetProperty("title").GetString(), trapJson.RootElement.GetProperty("title").GetString());

            string requestNumber = trapJson.RootElement.GetProperty("request").GetString() ?? "";
            IReadOnlyList<JsonElement> matches = await WaitLogAsync(site, Events.TrapUsed, requestNumber, cancellationToken);
            JsonElement entry = matches.Single();
            Check.Equal("Alarm", entry.GetProperty("weight").GetString());
            Check.Equal("old backup", entry.GetProperty("detail").GetString());
            Check.Equal("127.0.0.1", entry.GetProperty("from").GetString());
            Check.Equal(expectedAddress, entry.GetProperty("address").GetString());
            Check.Equal("", entry.GetProperty("who").GetString());
        }

        const int repeatCount = 10;
        int before = (await site.LogAsync("WEB-0410", cancellationToken)).Count;
        for (int i = 0; i < repeatCount; i++)
        {
            RawReply reply = await site.SendRawAsync("GET", "/hello", trapKey, null, cancellationToken);
            Check.Equal(401, reply.Status);
        }

        IReadOnlyList<JsonElement> allTraps = await WaitLogCountAsync(site, "WEB-0410", before + repeatCount, cancellationToken);
        Check.Equal(before + repeatCount, allTraps.Count);
        foreach (JsonElement row in allTraps)
        {
            Check.True(!row.TryGetProperty("times", out _), "event 410 must be written every time, not counted");
        }

        (string Name, string Text)[] odd =
        [
            ("old version", $"GET /hello HTTP/1.0\r\nHost: localhost:{site.Port}\r\nAuthorization: Bearer {trapKey}\r\n\r\n"),
            ("foreign site name", $"GET /hello HTTP/1.1\r\nHost: elsewhere\r\nAuthorization: Bearer {trapKey}\r\n\r\n"),
            ("unusual command", $"OPTIONS /hello HTTP/1.1\r\nHost: localhost:{site.Port}\r\nAuthorization: Bearer {trapKey}\r\n\r\n"),
            ("two keys", $"GET /hello HTTP/1.1\r\nHost: localhost:{site.Port}\r\nAuthorization: Bearer {wrongKey}\r\nAuthorization: Bearer {trapKey}\r\n\r\n"),
            ("small letters", $"GET /hello HTTP/1.1\r\nHost: localhost:{site.Port}\r\nAuthorization: Bearer {trapKey.ToLowerInvariant()}\r\n\r\n"),
            ("without its first word", $"GET /hello HTTP/1.1\r\nHost: localhost:{site.Port}\r\nAuthorization: {trapKey}\r\n\r\n"),
        ];
        int told = before + repeatCount;
        foreach ((string name, string text) in odd)
        {
            using System.Net.Sockets.Socket visitor = new(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            await visitor.ConnectAsync(System.Net.IPAddress.Loopback, site.Port, cancellationToken);
            await visitor.SendAsync(Encoding.ASCII.GetBytes(text), cancellationToken);
            Check.True(await visitor.ReceiveAsync(new byte[4096], cancellationToken) > 0, name);
            Check.Equal(++told, (await WaitLogCountAsync(site, "WEB-0410", told, cancellationToken)).Count, name);
        }

        LogReader reader = new(Path.Combine(place.Folder, "logs"), "test", TimeProvider.System, worldTime: true);
        LogAnswer refused = await reader.RefusedAsync("tester", 1, cancellationToken);
        Check.Contains("trap key", refused.ToText());
        LogAnswer incident = await reader.IncidentAsync("tester", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), cancellationToken);
        Check.Contains("old backup", incident.ToText());
        (string often, string todo) = Explain.Of(Events.TrapUsed);
        Check.True(often.Length > 0 && todo.Length > 0, "event 410 must have an explanation");
        Check.True(Explain.IsAlarm(Events.TrapUsed) && Explain.IsRefusal(Events.TrapUsed), "event 410 must be both an alarm and a refusal");

        using Place rateLimited = new();
        string limitedKey = await CreateTrapAsync(rateLimited.Folder, "flood trap", cancellationToken);
        await using TrapSite limitedSite = await TrapSite.OpenAsync(rateLimited.Folder, cancellationToken, settings: "copies = 1\nrequests_per_minute_network = 2");
        Check.Equal(401, (await limitedSite.SendRawAsync("GET", "/hello", limitedKey, null, cancellationToken)).Status);
        Check.Equal(401, (await limitedSite.SendRawAsync("GET", "/hello", limitedKey, null, cancellationToken)).Status);
        Check.Equal(429, (await limitedSite.SendRawAsync("GET", "/hello", limitedKey, null, cancellationToken)).Status);
        IReadOnlyList<JsonElement> limitedTraps = await WaitLogCountAsync(limitedSite, "WEB-0410", 3, cancellationToken);
        Check.Equal(3, limitedTraps.Count);
    }

    private static (TestPerson? Person, string? Trap) Both(People people, DefaultHttpContext context) => (people.Find(context.Request), people.TrapIn(context.Request));

    [Test]
    private static async Task Trap_key_timing_matches_wrong_key(CancellationToken cancellationToken)
    {
        using Place place = new();
        List<TrapEntry> entries = [];
        List<string> keys = [];
        for (int i = 0; i < TrapFile.MostTraps; i++)
        {
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            keys.Add(key);
            entries.Add(new TrapEntry($"trap-{i + 1}", DateTimeOffset.UtcNow, Sha256Hex(key)));
        }

        TrapFile.Write(place.Folder, entries);
        People people = new(WebSite.Usual.People, entries);
        Check.Equal<string?>(null, people.TrapProblem);
        string wrongKey = new('0', 64);

        DefaultHttpContext wrongContext = RequestWithKey(wrongKey);
        DefaultHttpContext firstContext = RequestWithKey(keys[0]);
        DefaultHttpContext lastContext = RequestWithKey(keys[^1]);
        for (int i = 0; i < 200; i++)
        {
            _ = Both(people, wrongContext);
            _ = Both(people, firstContext);
            _ = Both(people, lastContext);
        }

        long wrongTicks = 0, firstTicks = 0, lastTicks = 0;
        for (int i = 0; i < 4000; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            Check.Equal((null, (string?)null), Both(people, wrongContext));
            long t1 = Stopwatch.GetTimestamp();
            Check.Equal((null, "trap-1"), Both(people, firstContext));
            long t2 = Stopwatch.GetTimestamp();
            Check.Equal((null, "trap-100"), Both(people, lastContext));
            long t3 = Stopwatch.GetTimestamp();
            wrongTicks += t1 - t0;
            firstTicks += t2 - t1;
            lastTicks += t3 - t2;
        }

        double wrongMs = Stopwatch.GetElapsedTime(0, wrongTicks).TotalMilliseconds;
        double firstMs = Stopwatch.GetElapsedTime(0, firstTicks).TotalMilliseconds;
        double lastMs = Stopwatch.GetElapsedTime(0, lastTicks).TotalMilliseconds;
        double maxDiff = Math.Max(Math.Abs(firstMs - wrongMs), Math.Abs(lastMs - wrongMs));
        double minMs = Math.Min(wrongMs, Math.Min(firstMs, lastMs));
        Check.True(maxDiff <= Math.Max(5.0, minMs * 0.5), $"constant-time check differed: wrong={wrongMs:0.00}ms first={firstMs:0.00}ms last={lastMs:0.00}ms");

        await using TrapSite site = await TrapSite.OpenAsync(place.Folder, cancellationToken);
        _ = await site.SendRawAsync("GET", "/hello", wrongKey, null, cancellationToken);
        _ = await site.SendRawAsync("GET", "/hello", keys[0], null, cancellationToken);
        List<double> wrongHttp = [], firstHttp = [], lastHttp = [];
        for (int i = 0; i < 20; i++)
        {
            foreach ((string key, List<double> bucket) in new[] { (wrongKey, wrongHttp), (keys[0], firstHttp), (keys[^1], lastHttp) })
            {
                long begin = Stopwatch.GetTimestamp();
                RawReply reply = await site.SendRawAsync("GET", "/hello", key, null, cancellationToken);
                bucket.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
                Check.Equal(401, reply.Status);
            }
        }

        double medianWrong = Median(wrongHttp);
        double medianFirst = Median(firstHttp);
        double medianLast = Median(lastHttp);
        Check.True(Math.Abs(medianFirst - medianWrong) < 15.0 && Math.Abs(medianLast - medianWrong) < 15.0,
            $"HTTP median timing differed: wrong={medianWrong:0.00}ms first={medianFirst:0.00}ms last={medianLast:0.00}ms");
    }

    [Test]
    private static async Task Trap_key_never_signs_in_and_collision_refuses_start(CancellationToken cancellationToken)
    {
        string sharedKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        TrapEntry[] traps = [new("shared trap", DateTimeOffset.UtcNow, Sha256Hex(sharedKey))];
        People collided = new([new("ann", ["staff"])], traps, () => sharedKey);
        Check.True(collided.TrapProblem is not null, "matching real key and trap key must refuse start");

        DefaultHttpContext context = RequestWithKey(sharedKey);
        Check.Equal((null, "shared trap"), Both(collided, context));
        Check.Equal<TestPerson?>(null, collided.Find(context.Request));

        using Place place = new();
        string trapKey = await CreateTrapAsync(place.Folder, "secret trap", cancellationToken);
        Site siteWithWho = WebSite.Usual with
        {
            Addresses = [.. WebSite.Usual.Addresses, new("GET", "/who", SiteAddress.Everybody, [], [new("greeting", Field.TextKind, 0, 200, false)], 0)],
        };
        await using TrapSite site = await TrapSite.OpenAsync(place.Folder, cancellationToken, siteWithWho);
        foreach ((string method, string path, string? body) in new (string, string, string?)[]
        {
            ("GET", "/who", null),
            ("GET", "/staff", null),
            ("POST", "/echo", """{"title":"a","count":1}"""),
        })
        {
            RawReply reply = await site.SendRawAsync(method, path, trapKey, body, cancellationToken);
            Check.Equal(401, reply.Status);
            Check.DoesNotContain("ann", reply.Body);
            Check.DoesNotContain("staff", reply.Body);
        }
    }

    [Test]
    private static async Task Trap_key_never_appears_in_logs_live_files_or_answers(CancellationToken cancellationToken)
    {
        using Place place = new();
        (int code, string outText, string errText) = await RunToolAsync(place.Folder, ["trap", "leak check"], cancellationToken);
        Check.Equal((0, ""), (code, errText));
        string trapKey = ExtractKey(outText, "leak check");
        Check.Equal(1, CountOccurrences(outText, trapKey));

        List<string> answers = [];
        await using (TrapSite site = await TrapSite.OpenAsync(place.Folder, cancellationToken))
        {
            answers.Add((await site.SendRawAsync("GET", "/hello", trapKey, null, cancellationToken)).Body);
            answers.Add((await site.SendRawAsync("GET", "/staff", trapKey, null, cancellationToken)).Body);
            answers.Add((await site.SendRawAsync("POST", "/echo", trapKey, """{"title":"x","count":1}""", cancellationToken)).Body);
            answers.Add((await site.SendRawAsync("GET", "/missing", trapKey, null, cancellationToken)).Body);
            answers.Add(await site.Client.GetStringAsync("/hello", cancellationToken));

            string nowPath = Path.Combine(place.Folder, "logs", "live", "now.json");
            for (int i = 0; i < 100 && !File.Exists(nowPath); i++)
            {
                await Task.Delay(50, cancellationToken);
            }

            Check.True(File.Exists(nowPath), "live/now.json was not written");
            IReadOnlyList<JsonElement> rows = await WaitLogCountAsync(site, "WEB-0410", 4, cancellationToken);
            string firstNumber = rows[0].GetProperty("request").GetString() ?? "";

            LogReader reader = new(Path.Combine(place.Folder, "logs"), "test", TimeProvider.System, worldTime: true);
            answers.Add((await reader.RequestAsync("auditor", firstNumber, cancellationToken)).ToText());
            answers.Add((await reader.RefusedAsync("auditor", 1, cancellationToken)).ToText());
            answers.Add((await reader.IncidentAsync("auditor", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), cancellationToken)).ToText());
            answers.Add((await reader.MonthAsync(DateOnly.FromDateTime(DateTime.UtcNow), cancellationToken)).ToText());
            answers.Add(reader.Now().ToText());
            answers.Add((await reader.CheckAsync(cancellationToken)).ToText());
        }

        foreach (string answer in answers)
        {
            Check.Equal(0, CountOccurrences(answer, trapKey), "trap key appeared in answer");
        }

        foreach (string file in Directory.EnumerateFiles(place.Folder, "*", SearchOption.AllDirectories))
        {
            string content = OpenLog.Text(file);
            Check.Equal(0, CountOccurrences(content, trapKey), $"trap key appeared in {file}");
        }
    }

    private static async Task<string> CreateTrapAsync(string folder, string name, CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await RunCommandAsync(folder, ["trap", name], cancellationToken);
        Check.Equal((0, ""), (code, error));
        return ExtractKey(output, name);
    }

    private static string ExtractKey(string output, string name)
    {
        string prefix = $"Trap key for \"{name}\": ";
        string line = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Single(one => one.StartsWith(prefix, StringComparison.Ordinal));
        string key = line[prefix.Length..].Trim();
        Check.Equal(64, key.Length);
        Check.True(key.All(char.IsAsciiHexDigitUpper), "trap key must be 64 uppercase hex digits");
        return key;
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = 0; (index = text.IndexOf(value, index, StringComparison.OrdinalIgnoreCase)) >= 0; index += value.Length)
        {
            count++;
        }

        return count;
    }

    private static string HeadersWithoutRequestNumber(RawReply reply) =>
        string.Join('\n', reply.Headers
            .Where(static one => !one.Name.Equals("X-Request-Number", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static one => one.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static one => $"{one.Name}: {one.Value}"));

    private static async Task<IReadOnlyList<JsonElement>> WaitLogAsync(TrapSite site, EventKind kind, string requestNumber, CancellationToken cancellationToken)
    {
        string code = FormattableString.Invariant($"WEB-{kind.Number:0000}");
        for (int i = 0; i < 100; i++)
        {
            IReadOnlyList<JsonElement> rows = [.. (await site.LogAsync(code, cancellationToken)).Where(one => one.GetProperty("request").GetString() == requestNumber)];
            if (rows.Count > 0)
            {
                return rows;
            }

            await Task.Delay(20, cancellationToken);
        }

        Check.Fail($"Expected {code} for {requestNumber} in security log.");
        return [];
    }

    private static async Task<IReadOnlyList<JsonElement>> WaitLogCountAsync(TrapSite site, string code, int expected, CancellationToken cancellationToken)
    {
        for (int i = 0; i < 100; i++)
        {
            IReadOnlyList<JsonElement> rows = await site.LogAsync(code, cancellationToken);
            if (rows.Count >= expected)
            {
                return rows;
            }

            await Task.Delay(20, cancellationToken);
        }

        Check.Fail($"Expected at least {expected} {code} entries in security log.");
        return [];
    }

    private static Task<(int ExitCode, string Output, string Error)> RunCommandAsync(string folder, string[] args, CancellationToken cancellationToken)
    {
        StringWriter output = new();
        StringWriter errors = new();
        return RunInProcessAsync();

        async Task<(int ExitCode, string Output, string Error)> RunInProcessAsync()
        {
            int code = await TrapCommand.RunAsync(args, folder, output, errors, TimeProvider.System, cancellationToken);
            return (code, output.ToString(), errors.ToString());
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string folder, string[] args, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(ProcessRun.DotnetPath())
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "agniweb.dll"));
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("agniweb did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output, await error);
    }

    private static DefaultHttpContext RequestWithKey(string key)
    {
        DefaultHttpContext context = new();
        context.Request.Method = "GET";
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Scheme = "http";
        context.Request.Path = "/hello";
        context.Request.Headers.Host = "localhost:80";
        context.Request.Headers.Authorization = "Bearer " + key;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = "/hello";
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        return context;
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    private static void WritePrivateText(string folder, string text) =>
        WritePrivateBytes(folder, Encoding.UTF8.GetBytes(text));

    private static void WritePrivateBytes(string folder, byte[] bytes)
    {
        string path = Path.Combine(folder, TrapFile.FileName);
        File.Delete(path);
        using FileStream stream = LogFile.CreatePrivate(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None });
        stream.Write(bytes);
    }

    private static void MakeShared(string folder)
    {
        WritePrivateText(folder, "[]");
        string path = Path.Combine(folder, TrapFile.FileName);
        if (OperatingSystem.IsWindows())
        {
            GrantEveryone(path);
        }
        else
        {
            File.SetUnixFileMode(path, PrivateFile | UnixFileMode.GroupRead);
        }
    }

    private static void MakeDanglingLink(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            MakeShared(folder);
        }
        else
        {
            File.CreateSymbolicLink(Path.Combine(folder, TrapFile.FileName), Path.Combine(folder, "missing"));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void GrantEveryone(string path)
    {
        FileInfo file = new(path);
        FileSecurity security = file.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadData, AccessControlType.Allow));
        file.SetAccessControl(security);
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = PrivateTestFolder.Create("agniweb-traps-");

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
