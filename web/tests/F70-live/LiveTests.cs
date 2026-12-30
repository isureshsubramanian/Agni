using System.Runtime.Versioning;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Live;
using AgniWeb.Front;
using AgniWeb.Tests.Front;
using AgniWeb.Tests.Limits;

namespace AgniWeb.Tests.Live;

internal static class LiveTests
{
    [Test]
    private static async Task The_health_address_says_yes_or_no_and_nothing_else(CancellationToken cancellationToken)
    {
        await using LimitSite site = await LimitSite.OpenAsync(new() { Copies = 2 }, cancellationToken);
        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        Check.Equal(405, await site.AskAsync("DELETE", "/health", null, null, cancellationToken));
        for (int at = 0; at < 2; at++)
        {
            site.Vitals.Visited(false, false, "planted");
        }

        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        site.Vitals.Visited(false, false, "planted");
        site.Vitals.Visited(false, false, "planted");
        using HttpClient client = new(Loopback.Handler());
        using HttpResponseMessage sick = await client.GetAsync($"http://localhost:{site.Port}/health", cancellationToken);
        string body = await sick.Content.ReadAsStringAsync(cancellationToken);
        Check.Equal(503, (int)sick.StatusCode);
        Check.DoesNotContain("planted", body);
        Check.SameItems(["3 times in a row: planted"], site.Log.Details(Events.NotHealthy));
        site.Vitals.Visited(true, false, "");
        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        Check.SameItems([Events.ConfirmedOwnVisit], site.Log.Details(Events.HealthyAgain));

        LiveClock clock = new();
        Vitals busy = new(site.Vitals.Meter, site.Vitals.Memory, site.Log, TimeSpan.FromSeconds(40), clock);
        foreach ((int seconds, bool healthy) in new[] { (10, true), (10, true), (10, true), (10, true), (1, false) })
        {
            clock.Go(TimeSpan.FromSeconds(seconds));
            busy.Visited(false, true, "status 503");
            Check.Equal(healthy, busy.Healthy, "long work is allowed; only longer than the longest request is sick");
        }

        Task<int>[] slow = [.. Enumerable.Range(0, 2).Select(_ => site.AskAsync("GET", "/slow", null, null, cancellationToken))];
        await LimitSite.UntilAsync(() => site.Limits.PlacesTaken > 0, 5, "a slow request runs", cancellationToken);
        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        await Task.WhenAll(slow);
        LiveState counted = site.Vitals.Meter.Now(true, false);
        Check.True(counted.Steps.Any(static step => step.Name == "health answer") && counted.Addresses.Single(static one => one.Name == "GET /health").All.Judged == 0, "health questions say nothing about the speed of the program");
        Check.Equal(5L, counted.Addresses.Single(static one => one.Name == "GET /health").All.Replies, "public health replies include the 503");

        Site taken = new(0, [new("GET", "/health", SiteAddress.Everybody, [], [], 0)], []);
        Check.Contains("belongs to the web library", AddressBook.Read(taken, new Settings()).Problems.Single());
    }

    [Test]
    private static async Task The_website_visits_itself_through_the_real_door(CancellationToken cancellationToken)
    {
        await using LimitSite site = await LimitSite.OpenAsync(new() { Copies = 2, RequestsPerMinuteNetwork = 1 }, cancellationToken);
        await using (OwnVisit visits = new(site.Port, site.Vitals, static () => 0, TimeSpan.FromMilliseconds(20)))
        {
            await LimitSite.UntilAsync(() => Own(site)?.Times >= 5, 10, "five own visits", cancellationToken);
        }

        Check.Equal(0L, Own(site)!.Refused);
        DateTimeOffset? lastCheck = site.Vitals.Meter.Now(true, false).LastSuccessfulCheck;
        Check.True(lastCheck.HasValue, "the website records its successful visit");
        Check.Equal(0L, site.Vitals.Meter.Now(true, false).All.Requests, "own visits are not counted as requests");
        Check.Equal(0L, site.Vitals.Meter.Now(true, false).All.Replies, "own visits owe no reply record");
        Check.Equal(0, site.Log.Details(Events.Answered).Count, "own visits do not fill the log");
        using (HttpClient client = new(Loopback.Handler()))
        {
            client.DefaultRequestHeaders.Add(Vitals.OwnHeader, new string('A', 64));
            using HttpResponseMessage answer = await client.GetAsync($"http://localhost:{site.Port}/health", cancellationToken);
            Check.Equal(1L, site.Vitals.Meter.Now(true, false).All.Requests, "a stranger cannot hide behind the own visit");
            Check.Equal(lastCheck, site.Vitals.Meter.Now(true, false).LastSuccessfulCheck, "the public health request is separate");
        }

        await using (LimitSite full = await LimitSite.OpenAsync(new() { Copies = 1, ConnectionsPerNetwork = 10, IdleSeconds = 60 }, cancellationToken))
        {
            List<System.Net.Sockets.Socket> idle = [];
            for (int at = 0; at < 10; at++)
            {
                idle.Add(await LimitSite.ComeAsync(full.Port, LimitSite.Text("GET", "/hello", 0), cancellationToken));
                await LimitSite.ReadAsync(idle[^1], cancellationToken);
            }

            await using (OwnVisit visits = new(full.Port, full.Vitals, static () => 0, TimeSpan.FromMilliseconds(20)))
            {
                await LimitSite.UntilAsync(() => Own(full)?.Refused >= 5, 10, "five visits without a free connection", cancellationToken);
            }

            Check.True(full.Vitals.Healthy, "used-up connections say nothing about the program");
            idle.ForEach(static one => one.Dispose());
        }

        AddressBook book = AddressBook.Read(WebSite.Usual, new Settings()).Book;
        foreach ((bool alive, bool alreadySick, int alarms) in new[] { (true, false, 0), (false, false, 1), (true, true, 1) })
        {
            KeptLog log = new();
            Vitals vitals = TestVitals.Of(book, log);
            if (alreadySick)
            {
                for (int attempt = 0; attempt < Vitals.MostFailures; attempt++)
                {
                    vitals.Visited(false, false, "no answer");
                }
            }

            long answers = 0;
            await using (OwnVisit visits = new(1, vitals, () => alive ? ++answers : 0, TimeSpan.FromMilliseconds(1)))
            {
                await LimitSite.UntilAsync(() => vitals.Meter.Now(vitals.Healthy, false).Steps.Any(static step => step.Refused >= 5), 20, "five visits without a door", cancellationToken);
            }

            Check.Equal(alarms, log.Details(Events.NotHealthy).Count, "other work can defer the initial warning");
            Check.Equal(alarms == 0, vitals.Healthy, "a visitor reply cannot restore a failed self-check");
            Check.Equal(0, log.Details(Events.HealthyAgain).Count);
            Check.True(vitals.Meter.Now(vitals.Healthy, false).LastSuccessfulCheck is null, "failed visits never supply a success time");
            vitals.Visited(true, false, "");
            vitals.Visited(true, false, "");
            Check.True(vitals.Healthy, "the website answered its own visit");
            Check.Equal(alarms, log.Details(Events.HealthyAgain).Count, "one recovery per incident");
        }

        await using RunningSite real = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken);
        await RunningSite.WaitAsync(() => new LiveFolder(Path.Combine(real.Folder, "logs")).ReadState() is { LastSuccessfulCheck: { } check } report
            && report.Started <= check && check <= report.Time && report.Steps.Any(static step => step is { Name: "own visit", Times: > 0, Refused: 0 }),
            10, "the live file records the real website's successful check", cancellationToken);
    }

    [Test]
    private static async Task New_requests_are_refused_while_memory_is_short(CancellationToken cancellationToken)
    {
        LiveClock clock = new();
        long used = 50, garbage = 0;
        double machine = 0.5;
        int cleaned = 0;
        MemoryWatch watch = new(100, () => used + garbage, () => { garbage = 0; cleaned++; }, () => machine, clock);
        foreach ((long now, long waste, double load, bool room, int cleanings) in new[]
        {
            (99L, 0L, 0.5, true, 0), (60L, 80L, 0.5, true, 1), (60L, 80L, 0.5, true, 1), (100L, 0L, 0.5, true, 1), (100L, 0L, 0.5, false, 2), (95L, 0L, 0.5, false, 2),
            (89L, 0L, 0.5, true, 2), (10L, 0L, 0.95, false, 2), (10L, 0L, 0.94, true, 2),
        })
        {
            (used, garbage, machine) = (now, waste, load);
            clock.Go(TimeSpan.FromSeconds(1));
            Check.Equal((room, cleanings), (watch.HasRoom(), cleaned), $"{now} used, {waste} waste, machine {load}");
        }

        used = 1000;
        Check.True(watch.HasRoom(), "it looks at most once a second");
        bool full = true;
        await using LimitSite site = await LimitSite.OpenAsync(new() { Copies = 2 }, cancellationToken, new MemoryWatch(100, () => full ? 1000 : 1, static () => { }, static () => 0, TimeProvider.System));
        Check.Equal(503, await site.AskAsync("GET", "/hello", null, null, cancellationToken));
        await LimitSite.UntilAsync(() => site.Log.Details(Events.LimitReached).Count > 0, 5, "the refusal is in the log", cancellationToken);
        Check.SameItems(["memory"], site.Log.Details(Events.LimitReached));
        full = false;
        await Task.Delay(1100, cancellationToken);
        Check.Equal(200, await site.AskAsync("GET", "/hello", null, null, cancellationToken));
        Check.True(MemoryWatch.OfThisProgram(new Settings()).HasRoom(), "a normal computer has room");
        const long megabyte = 1024 * 1024;
        Settings little = new() { Copies = 1, Connections = 100 };
        Check.Equal((512 * megabyte, 192 * megabyte), (MemoryWatch.Limit(little, 16_000 * megabyte), MemoryWatch.Limit(little, 256 * megabyte)), "the limit follows the settings and the computer");
        Check.True(MemoryWatch.Limit(new Settings(), 16_000 * megabyte) > 1_000 * megabyte, "many connections need more");
        await using WebSite small = await WebSite.OpenAsync(cancellationToken, new Site(0, [new("POST", "/keep", SiteAddress.SignedIn, [new("title", Field.TextKind, 0, 1_000_000, false)], [], 950_000)], [new("ann", [])]), "copies = 1\nconnections = 100");
        string large = "{\"title\":\"" + new string('x', 900_000) + "\"}";
        int busy = 0;
        for (int at = 0; at < 150; at++)
        {
            busy += (await small.SendAsync("POST", "/keep", "ann", large, cancellationToken)).Status == 404 ? 0 : 1;
        }

        Check.Equal(0, busy, "waste of finished requests is no reason to refuse");
    }

    [Test]
    private static Task Counting_is_right_and_bounded(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LiveClock clock = new();
        LiveMeter meter = new(["GET /a"], new LiveTarget(100, 99), "1", clock);
        meter.Count("GET /a", LiveResult.Answered, TimeSpan.FromMilliseconds(50));
        meter.Count("GET /a", LiveResult.Failed, TimeSpan.FromMilliseconds(150));
        meter.Count("GET /a", LiveResult.Refused, TimeSpan.FromMilliseconds(900));
        clock.Go(TimeSpan.FromSeconds(61));
        for (int at = 0; at < 1000; at++)
        {
            meter.Count($"GET /invented{at}", LiveResult.Refused, TimeSpan.Zero);
            meter.Step($"invented {at}", TimeSpan.FromMilliseconds(1), false);
        }

        LiveState state = meter.Now(true, false);
        Check.Equal(new LiveCount(3, 1, 1, 1, 0, 50, 50) { Replies = 1 }, state.Addresses.Single(static one => one.Name == "GET /a").All);
        Check.Equal((0L, 1L, 1L), (state.Minute.Replies, state.FiveMinutes.Replies, state.All.Replies));
        Check.Equal((0L, 1000L, 1003L, 1003L), (state.Addresses.Single(static one => one.Name == "GET /a").Minute.Requests, state.Minute.Requests, state.FiveMinutes.Requests, state.All.Requests));
        Check.Equal((100.0, 50.0), (state.FiveMinutes.InTime, state.All.Average));
        Check.Equal(98.9, (LiveCount.None with { Judged = 1000, Late = 11 }).ShownInTime + 0.0);
        Check.Equal(98.9, (LiveCount.None with { Judged = 10_000, Late = 104 }).ShownInTime + 0.0);
        Check.True(state.Addresses.Count == 2 && state.Steps.Count <= 51, "invented names do not fill the memory");
        clock.Go(TimeSpan.FromSeconds(301));
        Check.Equal(0L, meter.Now(true, false).FiveMinutes.Requests);

        for (int at = 0; at < 500; at++)
        {
            meter.Keep(new LiveTrace($"{at}", DateTimeOffset.UnixEpoch.AddSeconds(at), "GET /a", at < 10 ? 500 : 200, 1, []));
        }

        Check.Equal((60, 10), (meter.Traces().Length, meter.Traces().Count(static one => one.Status == 500)), "slow requests do not push out the failed ones");
        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_missed_target_is_logged_once_and_its_end_too(CancellationToken cancellationToken)
    {
        using Place place = new();
        LiveClock clock = new();
        KeptLog log = new();
        LiveMeter meter = new(["GET /a"], new LiveTarget(100, 99), "1", clock);
        await using LiveWriter writer = new(meter, new LiveFolder(place.Folder), log, static () => true, TimeProvider.System);
        foreach ((int count, int took, int judgements, int slow, int fast) in new[]
        {
            (19, 500, 5, 0, 0), (1, 500, 2, 0, 0), (0, 0, 1, 1, 0), (10, 500, 5, 1, 0), (0, 301, 5, 1, 0), (10, 500, 5, 1, 0), (20, 10, 2, 1, 0), (0, 302, 5, 1, 0), (20, 10, 2, 1, 0), (0, 0, 5, 1, 1),
        })
        {
            clock.Go(TimeSpan.FromSeconds(count == 0 ? took : 0));
            for (int at = 0; at < count; at++)
            {
                meter.Count("GET /a", LiveResult.Answered, TimeSpan.FromMilliseconds(took));
            }

            for (int at = 0; at < judgements; at++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.JudgeTarget();
            }

            Check.Equal((slow, fast), (log.Details(Events.TooSlow).Count, log.Details(Events.FastAgain).Count), $"{count} answers of {took} ms");
        }

        Check.Equal("0.0 of 100 answers within 100 ms, planned are 99", log.Details(Events.TooSlow).Single());
    }

    [Test]
    private static async Task The_view_shows_what_happened_and_nothing_personal(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, null, "copies = 2\ntarget_milliseconds = 200\nversion = 7.8");
        for (int at = 0; at < 3; at++)
        {
            Check.Equal(200, (await site.SendAsync("POST", "/echo", "ann", """{"title":"private words","count":3}""", cancellationToken)).Status);
        }

        Check.Equal(404, (await site.SendAsync("GET", "/invented/secret-path", null, null, cancellationToken)).Status);
        Check.Equal(200, (await site.SendAsync("GET", "/slow", null, null, cancellationToken)).Status);
        Check.Equal(500, (await site.SendAsync("GET", "/end", null, null, cancellationToken)).Status);
        string logs = Path.Combine(site.Folder, "logs");
        await RunningSite.WaitAsync(() => new LiveFolder(logs).ReadState()?.All.Requests == 6 && new LiveFolder(logs).ReadTraces().Length >= 2, 10, "all six requests are counted", cancellationToken);
        (int code, string text) = await AskAsync(logs, "now", cancellationToken);
        Check.Equal(0, code, text);
        foreach (string part in new[] { "The website works.", "Version 7.8", "last minute 6 1 1", "POST /echo 3 0 0", "(unknown address) 1 1 0", "busy copies", "of 2", "TOO SLOW" })
        {
            Check.Contains(part.Replace("of 2", "2", StringComparison.Ordinal), OneSpace(text));
        }

        (_, string parts) = await AskAsync(logs, "parts", cancellationToken);
        Check.Contains("address book", parts);
        Check.Contains("your program", parts);
        (_, string slow) = await AskAsync(logs, "slow", cancellationToken);
        Check.Contains("your program, 1", slow);
        string number = new LiveFolder(logs).ReadTraces().First(static one => one.Status == 200).Request;
        (_, string trace) = await AskAsync(logs, "number " + number, cancellationToken);
        Check.Contains("Where the time went", trace);
        Check.Contains("waiting for a free copy", trace);
        string all = OpenLog.Text(Path.Combine(logs, "live", "now.json")) + OpenLog.Text(Path.Combine(logs, "live", "slow.json"));
        foreach (string hidden in new[] { "private words", "secret-path", "ann", "person", "127.0.0.1", site.Keys["ann"] })
        {
            Check.DoesNotContain(hidden, all);
        }

        if (!OperatingSystem.IsWindows())
        {
            foreach (string file in Directory.GetFiles(Path.Combine(logs, "live")))
            {
                Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file), "only the owner may read");
            }
        }
    }

    [Test]
    private static async Task Old_or_changed_files_do_not_fool_the_view(CancellationToken cancellationToken)
    {
        using Place place = new();
        LiveFolder folder = new(place.Folder);
        LiveMeter meter = new(["GET /a\u001b[2J"], new LiveTarget(100, 99), "\u001b[31m1", TimeProvider.System);
        meter.Count("GET /a\u001b[2J", LiveResult.Answered, TimeSpan.FromMilliseconds(1));
        LiveState now = meter.Now(true, false);
        string state = Path.Combine(place.Folder, "live", "now.json");
        foreach ((string name, Action change, int code, string told) in new (string, Action, int, string)[]
        {
            ("nothing yet", static () => { }, 1, "has not left a sign of life"),
            ("works", () => folder.Write(now), 0, "The website works."),
            ("older report", () => folder.Write(now with { Minute = now.Minute with { Replies = null } }), 0, "The website works."),
            ("too many replies", () => folder.Write(now with { Minute = now.Minute with { Replies = 2 } }), 3, "is damaged"),
            ("fewer replies than timed answers", () => folder.Write(now with { Minute = now.Minute with { Replies = 0 } }), 3, "is damaged"),
            ("sick", () => folder.Write(now with { Healthy = false }), 1, "does NOT answer its own visit"),
            ("old", () => folder.Write(now with { Time = now.Time.AddSeconds(-11) }), 1, "does not run, or it hangs"),
            ("stopped", () => folder.Write(now with { Stopped = true }), 1, "was stopped at"),
            ("rubbish", () => File.WriteAllText(state, "{\"time\":"), 3, "is damaged"),
            ("nothing in a list", () => File.WriteAllText(state, Text(now).Replace("\"steps\":[]", "\"steps\":[null]", StringComparison.Ordinal)), 3, "is damaged"),
            ("below zero", () => folder.Write(now with { Minute = now.Minute with { Requests = -1 } }), 3, "is damaged"),
            ("the future", () => folder.Write(now with { Time = now.Time.AddYears(5) }), 3, "in the future"),
            ("all fails", () => folder.Write(now with { FiveMinutes = LiveCount.None with { Requests = 300, Failed = 4 } }), 1, "many requests FAIL"),
            ("empty list", () => File.WriteAllText(state, "{}"), 3, "is damaged"),
            ("huge", () => File.WriteAllText(state, new string(' ', 2_000_000)), 3, "too large"),
        })
        {
            change();
            (int found, string text) = await AskAsync(place.Folder, "now", cancellationToken);
            Check.Equal(code, found, name);
            Check.Contains(told, text);
            Check.True(!text.Contains('\u001b', StringComparison.Ordinal), "nothing controls the terminal");
        }

        File.WriteAllText(Path.Combine(place.Folder, "live", "slow.json"), "[null]");
        (int slow, string answer) = await AskAsync(place.Folder, "slow", cancellationToken);
        Check.Equal(3, slow, answer);
        string page = AgniWatch.Tool.LiveScreen.Page(string.Join('\n', Enumerable.Repeat(new string('x', 200), 50)), 80, 24);
        Check.Equal((23, 79), (page.Split('\n').Length, page.Split('\n').Max(static line => line.Length)));
        Check.Contains("make the window taller", page);
    }

    [Test]
    private static async Task A_sudden_end_is_told_at_the_next_start(CancellationToken cancellationToken)
    {
        LiveState running = new LiveMeter([], new LiveTarget(100, 99), "1", TimeProvider.System).Now(true, false);
        foreach ((string name, EventKind[] events, bool? stopped, int told) in new (string, EventKind[], bool?, int)[]
        {
            ("first start", [], null, 0), ("nothing known", [], false, 0), ("proper stop", [Events.Started, Events.AskedToStop, Events.Stopped], null, 0),
            ("asked, then cut off", [Events.Started, Events.AskedToStop], false, 0), ("sudden", [Events.Started, Events.Answered], true, 1),
            ("a refused start in between", [Events.Started, Events.StartRefused], null, 1), ("started in an older file", [Events.Answered], false, 1), ("crash", [Events.Started, Events.Crashed], null, 0),
        })
        {
            using Place old = new();
            LiveFolder before = new(old.Folder);
            await using (FileEventLog first = new(old.Folder, "1"))
            {
                foreach (EventKind kind in events)
                {
                    first.Write(new Happening(kind));
                    await Task.Delay(20, cancellationToken);
                }
            }

            _ = stopped is not { } isStopped || before.Write(running with { Stopped = isStopped });
            await using FileEventLog second = new(old.Folder, "1");
            KeptLog log = new();
            CrashNote.TellLastRun(second.LastRun, before, log);
            Check.Equal(told, log.Details(Events.EndedWithoutStop).Count, name);
        }

        foreach ((EventKind last, int told) in new[] { (Events.Answered, 1), (Events.Stopped, 0) })
        {
            using Place days = new();
            DayClock clock = new() { Now = new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero) };
            await WriteAsync(days, clock, Events.Started, last);
            clock.Now = clock.Now.AddDays(2);
            await WriteAsync(days, clock, Events.StartRefused);
            clock.Now = clock.Now.AddDays(1);
            await using FileEventLog now = new(days.Folder, "1", clock);
            KeptLog log = new();
            CrashNote.TellLastRun(now.LastRun, new LiveFolder(days.Folder), log);
            Check.Equal(told, log.Details(Events.EndedWithoutStop).Count(static one => one.Contains("2026-09-20", StringComparison.Ordinal)), $"an older day ended with {last.Meaning}");
        }

        using Place odd = new();
        await WriteAsync(odd, new DayClock { Now = DateTimeOffset.UtcNow }, Events.Started);
        await File.AppendAllTextAsync(Path.Combine(odd.Folder, "security.log"), "[]\n", cancellationToken);
        await using (FileEventLog refused = new(odd.Folder, "1"))
        {
            Check.Contains("damaged or was changed", refused.Problem);
        }

        KeptLog crash = new();
        try
        {
            await CrashNote.GuardAsync(crash, static () => throw new InvalidOperationException("a secret"));
            Check.Fail("A crash must stay a crash.");
        }
        catch (InvalidOperationException)
        {
            Check.DoesNotContain("secret", crash.Details(Events.Crashed).Single());
        }

        await using (WebSite site = await WebSite.OpenAsync(cancellationToken))
        {
            string logs = Path.Combine(site.Folder, "logs");
            await RunningSite.WaitAsync(() => new LiveFolder(logs).ReadState() is { Stopped: false }, 5, "the first sign of life", cancellationToken);
            Check.Equal(0, (await site.LogAsync("WEB-0103", cancellationToken)).Count);
            site.AskToStop();
            await RunningSite.WaitAsync(() => new LiveFolder(logs).ReadState() is { Stopped: true }, 5, "the stop is told", cancellationToken);
            Check.True((await site.LogAsync("WEB-0104", cancellationToken)).Count == 1, "the request to stop is in the log");
        }

        if (!OperatingSystem.IsWindows())
        {
            await OpenLiveFolderStopsNothingAsync(cancellationToken);
        }

        try
        {
            throw new InvalidOperationException("a secret in the message");
        }
        catch (InvalidOperationException problem)
        {
            string note = CrashNote.Of(problem);
            Check.Contains("InvalidOperationException at AgniWeb.Tests.Live.LiveTests", note);
            Check.DoesNotContain("secret", note);
        }

        Check.Equal(("it crashed", "it was killed, perhaps because the memory was short", "it ended by itself"), (CrashNote.WordsFor(134), CrashNote.WordsFor(137), CrashNote.WordsFor(3)));
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task OpenLiveFolderStopsNothingAsync(CancellationToken cancellationToken)
    {
        using Place place = new();
        await using (FileEventLog first = new(place.Folder, "1"))
        {
            first.Write(new Happening(Events.Started));
        }

        LiveFolder live = new(place.Folder);
        live.Write(new LiveMeter([], new LiveTarget(100, 99), "1", TimeProvider.System).Now(true, false));
        string folder = Path.Combine(place.Folder, "live");
        File.SetUnixFileMode(folder, (UnixFileMode)0b111_101_101);
        KeptLog kept = new();
        await using FileEventLog second = new(place.Folder, "1");
        CrashNote.TellLastRun(second.LastRun, live, kept);
        Check.Equal(1, kept.Details(Events.EndedWithoutStop).Count, "wrong rights on the live folder hide nothing and stop nothing");
        (int code, string text) = await AskAsync(place.Folder, "now", cancellationToken);
        Check.Equal(3, code);
        Check.Contains("chmod 700", text);
        LiveMeter meter = new(["GET /a"], new LiveTarget(100, 99), "1", TimeProvider.System);
        await using (new LiveWriter(meter, live, kept, static () => true, TimeProvider.System))
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await RunningSite.WaitAsync(() => live.ReadState() is { Healthy: true, Addresses.Count: 0 }, 10, "the live view recovers", cancellationToken);
        }
    }

    private static string Text(LiveState state)
    {
        using Place place = new();
        new LiveFolder(place.Folder).Write(state);
        return File.ReadAllText(Path.Combine(place.Folder, "live", "now.json"));
    }

    private static LiveStep? Own(LimitSite site) => site.Vitals.Meter.Now(true, false).Steps.SingleOrDefault(static step => step.Name == "own visit");

    private static string OneSpace(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static async Task<(int Code, string Text)> AskAsync(string folder, string question, CancellationToken cancellationToken)
    {
        using StringWriter output = new();
        int code = await AgniWatch.Tool.Program.RunAsync([.. question.Split(' '), "--log", folder], output, output, TimeProvider.System, cancellationToken);
        return (code, output.ToString());
    }

    private static async Task WriteAsync(Place place, DayClock clock, params EventKind[] events)
    {
        await using FileEventLog log = new(place.Folder, "1", clock);
        foreach (EventKind kind in events)
        {
            log.Write(new Happening(kind));
            await Task.Delay(20);
        }
    }

    private sealed class DayClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class LiveClock : TimeProvider
    {
        private long now = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => now;

        public void Go(TimeSpan passed) => now += passed.Ticks;
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = PrivateTestFolder.Create("agni-live-");

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
