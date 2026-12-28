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
            site.Vitals.Visited(false, "planted");
        }

        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        site.Vitals.Visited(false, "planted");
        site.Vitals.Visited(false, "planted");
        using HttpClient client = new(Loopback.Handler());
        using HttpResponseMessage sick = await client.GetAsync($"http://localhost:{site.Port}/health", cancellationToken);
        string body = await sick.Content.ReadAsStringAsync(cancellationToken);
        Check.Equal(503, (int)sick.StatusCode);
        Check.DoesNotContain("planted", body);
        Check.SameItems(["3 times in a row: planted"], site.Log.Details(Events.NotHealthy));
        site.Vitals.Visited(true, "");
        Check.Equal(200, await site.AskAsync("GET", "/health", null, null, cancellationToken));
        Check.Equal(1, site.Log.Details(Events.HealthyAgain).Count);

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
        Check.Equal(0L, site.Vitals.Meter.Now(true, false).All.Requests, "own visits are not counted as requests");
        Check.Equal(0, site.Log.Details(Events.Answered).Count, "own visits do not fill the log");
        using (HttpClient client = new(Loopback.Handler()))
        {
            client.DefaultRequestHeaders.Add(Vitals.OwnHeader, new string('A', 64));
            using HttpResponseMessage answer = await client.GetAsync($"http://localhost:{site.Port}/health", cancellationToken);
            Check.Equal(1L, site.Vitals.Meter.Now(true, false).All.Requests, "a stranger cannot hide behind the own visit");
        }

        KeptLog log = new();
        AddressBook book = AddressBook.Read(WebSite.Usual, new Settings()).Book;
        foreach ((bool alive, int alarms) in new[] { (true, 0), (false, 1) })
        {
            Vitals vitals = TestVitals.Of(book, log);
            long answers = 0;
            await using OwnVisit visits = new(1, vitals, () => alive ? ++answers : 0, TimeSpan.FromMilliseconds(1));
            await LimitSite.UntilAsync(() => vitals.Meter.Now(true, false).Steps.Any(static step => step.Refused >= 5), 20, "five visits without a door", cancellationToken);
            Check.Equal(alarms, log.Details(Events.NotHealthy).Count, "a busy website that still answers is not sick");
        }

        await using RunningSite real = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken);
        await RunningSite.WaitAsync(() => new LiveFolder(Path.Combine(real.Folder, "logs")).ReadState()?.Steps.Any(static step => step is { Name: "own visit", Times: > 0, Refused: 0 }) == true, 10, "a real copy answers the own visit", cancellationToken);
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
            (99L, 0L, 0.5, true, 0), (60L, 80L, 0.5, true, 1), (100L, 0L, 0.5, false, 1), (95L, 0L, 0.5, false, 1),
            (89L, 0L, 0.5, true, 1), (10L, 0L, 0.95, false, 1), (10L, 0L, 0.94, true, 1),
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
        Check.Equal(new LiveCount(3, 1, 1, 2, 1, 200, 150), state.Addresses.Single(static one => one.Name == "GET /a").All);
        Check.Equal((0L, 1000L, 1003L, 1003L), (state.Addresses.Single(static one => one.Name == "GET /a").Minute.Requests, state.Minute.Requests, state.FiveMinutes.Requests, state.All.Requests));
        Check.Equal((50.0, 100.0), (state.FiveMinutes.InTime, state.All.Average));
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
            (19, 500, 5, 0, 0), (1, 500, 2, 0, 0), (0, 0, 1, 1, 0), (10, 500, 5, 1, 0), (5000, 10, 2, 1, 0), (0, 0, 5, 1, 1),
        })
        {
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
        foreach (string part in new[] { "The website works.", "Version 7.8", "last minute 6 1 1", "POST /echo 3 0 0", "(unknown address) 1 1 0", "busy copies", "of 2", "TOO SLOW", "address book", "your program" })
        {
            Check.Contains(part.Replace("of 2", "2", StringComparison.Ordinal), OneSpace(text));
        }

        (_, string slow) = await AskAsync(logs, "slow", cancellationToken);
        Check.Contains("your program, 1", slow);
        string number = new LiveFolder(logs).ReadTraces().First(static one => one.Status == 200).Request;
        (_, string trace) = await AskAsync(logs, "number " + number, cancellationToken);
        Check.Contains("Where the time went", trace);
        Check.Contains("waiting for a free copy", trace);
        string all = string.Concat(Directory.GetFiles(Path.Combine(logs, "live")).Select(OpenLog.Text));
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
            ("sick", () => folder.Write(now with { Healthy = false }), 1, "does NOT answer its own visit"),
            ("old", () => folder.Write(now with { Time = now.Time.AddSeconds(-11) }), 1, "does not run, or it hangs"),
            ("stopped", () => folder.Write(now with { Stopped = true }), 1, "was stopped at"),
            ("rubbish", () => File.WriteAllText(state, "{\"time\":"), 1, "has not left a sign of life"),
            ("empty list", () => File.WriteAllText(state, "{}"), 1, "has not left a sign of life"),
            ("huge", () => File.WriteAllText(state, new string(' ', 2_000_000)), 1, "has not left a sign of life"),
        })
        {
            change();
            (int found, string text) = await AskAsync(place.Folder, "now", cancellationToken);
            Check.Equal(code, found, name);
            Check.Contains(told, text);
            Check.True(!text.Contains('\u001b', StringComparison.Ordinal), "nothing controls the terminal");
        }

        string page = AgniWatch.Tool.LiveScreen.Page(string.Join('\n', Enumerable.Repeat(new string('x', 200), 50)), 80, 24);
        Check.Equal((23, 79), (page.Split('\n').Length, page.Split('\n').Max(static line => line.Length)));
        Check.Contains("make the window taller", page);
    }

    [Test]
    private static async Task A_sudden_end_is_told_at_the_next_start(CancellationToken cancellationToken)
    {
        using Place place = new();
        LiveFolder live = new(place.Folder);
        LiveState running = new LiveMeter([], new LiveTarget(100, 99), "1", TimeProvider.System).Now(true, false);
        foreach ((LiveState? last, int told) in new (LiveState?, int)[] { (null, 0), (running with { Stopped = true }, 0), (running, 1) })
        {
            KeptLog log = new();
            _ = last is null || live.Write(last);
            CrashNote.TellLastRun(live, log);
            Check.Equal(told, log.Details(Events.EndedWithoutStop).Count);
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

    private static LiveStep? Own(LimitSite site) => site.Vitals.Meter.Now(true, false).Steps.SingleOrDefault(static step => step.Name == "own visit");

    private static string OneSpace(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static async Task<(int Code, string Text)> AskAsync(string folder, string question, CancellationToken cancellationToken)
    {
        using StringWriter output = new();
        int code = await AgniWatch.Tool.Program.RunAsync([.. question.Split(' '), "--log", folder], output, output, TimeProvider.System, cancellationToken);
        return (code, output.ToString());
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
        public string Folder { get; } = Directory.CreateTempSubdirectory("agni-live-").FullName;

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
