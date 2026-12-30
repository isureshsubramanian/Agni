using System.Diagnostics;
using System.Globalization;
using System.Net;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Live;
using AgniWatch.Switches;
using AgniWeb.Front;
using AgniWeb.Tests.Front;
using AgniWeb.Tool;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Tests.Switches;

internal static class SwitchTests
{
    private const string Note = """{"title":"hello","count":1}""";

    [Test]
    private static async Task The_command_requires_a_safe_target_and_reason(CancellationToken cancellationToken)
    {
        using Files files = new();
        (string[] Words, string Error)[] rows =
        [
            (["read-only", "on"], "--why"),
            (["keys", "off", "--why", " "], "up to 200"),
            (["keys", "off", "--why", new string('x', 201)], "up to 200"),
            (["block", "person", "0", "--why", "test"], "starting at 1"),
            (["block", "person", "2147483648", "--why", "test"], "starting at 1"),
            (["block", "network", "127.0.0.1", "--why", "test"], "own address"),
            (["block", "network", "::ffff:127.0.0.1", "--why", "test"], "own address"),
            (["block", "network", "::1", "--why", "test"], "own address"),
            (["block", "network", "10.0.0.9/24", "--why", "test"], "not valid"),
            (["block", "network", "10.9", "--why", "test"], "not valid"),
            (["read-only", "on", "--log", "../logs", "--why", "test"], "No website was ever started here"),
            (["read-only", "on", "--why", "test"], "No website was ever started here"),
            (["keys", "off", "--why", "key shown?remove"], "question mark"),
            (["keys", "off", "--why", "test", "--why", "second"], "not understood"),
        ];

        foreach ((string[] words, string error) in rows)
        {
            (int code, string output, string errors) = await CommandAsync(files.Root, words, cancellationToken);
            Check.True(code != 0, string.Join(' ', words));
            Check.Equal("", output);
            Check.Contains(error, errors);
        }

        Check.True(!Directory.Exists(Path.Combine(files.Root, "logs")), "invalid commands did not create settings");
    }

    [Test]
    private static async Task Saved_settings_are_private_and_loaded_at_start(CancellationToken cancellationToken)
    {
        using Files files = new("records/incident");
        (string[] Words, string Kind, string Target, string Why)[] rows =
        [
            (["read-only", "on"], SwitchEntry.ReadOnly, "", new string('x', 200)),
            (["keys", "off"], SwitchEntry.Keys, "", "key shown, remove this"),
            (["block", "person", "02"], SwitchEntry.Person, "2", "person"),
            (["block", "network", "2001:db8:1:2::1234"], SwitchEntry.Network, "2001:db8:1:2::/64", "network"),
        ];

        foreach ((string[] words, _, _, string why) in rows)
        {
            await SetAsync(files.Root, [.. words, "--log", "records/incident", "--why", why], cancellationToken);
        }

        SwitchEntry[] entries = await files.File.ReadAsync(cancellationToken);
        Check.SameItems(rows.Select(static one => (one.Kind, one.Target)), entries.Select(static one => (one.Kind, one.Target)));
        Check.Equal("key shown, remove this", entries.Single(static one => one.Kind == SwitchEntry.Keys).Why);
        Check.True(entries.All(static one => one.Who == LogText.Clean(Environment.UserName)), "the computer account was saved");
        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(files.Path));
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(files.Path)!));
        }

        Check.Equal(0, Directory.GetFiles(Path.GetDirectoryName(files.Path)!, "*.next").Length);
        foreach (bool show in new[] { false, true })
        {
            (int code, string answer, string errors) = await CommandAsync(files.Root, ["--log", "records/incident"], cancellationToken, show);
            Check.Equal(0, code, errors);
            Check.Contains("Read-only is on. Keys are off.", answer);
            Check.Contains("People blocked: 1. Networks blocked: 1.", answer);
            Check.Contains("place in the site's list of people", answer);
            Check.Equal(show, answer.Contains("2001:db8:1:2::/64", StringComparison.Ordinal));
            Check.Equal(show, answer.Contains("Blocked person 2", StringComparison.Ordinal));
            Check.DoesNotContain("key shown", answer);
        }

        KeptLog log = new();
        await using SwitchWatch watch = new(files.File, log, static _ => { });
        await watch.RefreshAsync(cancellationToken);
        Check.True(watch.Now.ReadOnly && watch.Now.KeysOff, "saved settings were used at startup");
        Check.Equal(403, watch.Now.JudgePerson("2")?.Status);
        Check.Equal(rows.Length, log.Events.Count(static one => one.Kind == Events.SwitchChanged));

        foreach (string setting in new[] { "off", "on", "off" })
        {
            await SetAsync(files.Root, ["read-only", setting, "--log", "records/incident", "--why", "rapid change"], cancellationToken);
        }

        await watch.RefreshAsync(cancellationToken);
        Check.True(!watch.Now.ReadOnly, "the latest setting applies");
        Check.SameItems(["read-only off: rapid change", "read-only on: rapid change", "read-only off: rapid change"],
            log.Events.Skip(rows.Length).Select(static one => one.Detail).ToArray());

        if (OperatingSystem.IsWindows())
        {
            SwitchEntry on = entries.Single(static one => one.Kind == SwitchEntry.ReadOnly);
            SwitchEntry off = on with { On = false, Id = Guid.NewGuid() };
            foreach (string row in new[] { "reader released", "reader held", "cancelled" })
            {
                using Files trial = new();
                using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                await trial.File.SetAsync(on, cancellationToken);
                await using FileStream reader = LogFile.OpenRead(trial.Path, FileOptions.Asynchronous);
                RetryClock clock = new(() =>
                {
                    if (row == "reader released")
                    {
                        reader.Dispose();
                    }
                    else if (row == "cancelled")
                    {
                        stop.Cancel();
                    }
                });
                SwitchFile writer = new(trial.Root, "logs", clock);
                try
                {
                    bool saved = await writer.SetAsync(off, stop.Token);
                    Check.True(saved && row == "reader released", row);
                }
                catch (UnauthorizedAccessException) when (row == "reader held")
                {
                }
                catch (OperationCanceledException error) when (row == "cancelled" && error.CancellationToken == stop.Token)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                Check.Equal(1, clock.Delays, row);
                SwitchEntry[] expected = row == "reader released" ? [on, off] : [on];
                SwitchEntry[] actual = await trial.File.ReadAsync(cancellationToken);
                Check.True(expected.SequenceEqual(actual), row);
                Check.Equal(0, Directory.GetFiles(Path.GetDirectoryName(trial.Path)!, "*.next").Length, row);
            }
        }
    }

    private sealed class RetryClock(Action onDelay) : TimeProvider
    {
        public int Delays { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Check.Equal(TimeSpan.FromMilliseconds(100), dueTime);
            Delays++;
            onDelay();
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    [Test]
    private static async Task A_running_website_obeys_changes_and_records_them(CancellationToken cancellationToken)
    {
        SiteAddress read = Access.DeclarationRows.View;
        Site sample = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses, read with { Gives = read.Takes }] };
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, sample);
        (string[] Words, string Method, string Path, string? Person, int Status, string Sentence, string Event)[] rows =
        [
            (["read-only", "on"], "POST", "/echo", "ann", 503, "read-only", "WEB-1102"),
            (["read-only", "off"], "POST", "/echo", "ann", 200, "hello", "WEB-0200"),
            (["block", "person", "2"], "GET", "/hello", "ben", 403, "This person is blocked.", "WEB-1103"),
            (["unblock", "person", "2"], "GET", "/hello", "ben", 200, "hello", "WEB-0200"),
            (["keys", "off"], "GET", "/staff", "sue", 401, "Sign-in is paused.", "WEB-1105"),
            (["keys", "on"], "GET", "/staff", "sue", 200, "staff", "WEB-0200"),
        ];

        foreach ((string[] words, string method, string path, string? person, int status, string sentence, string kind) in rows)
        {
            await SetAsync(site.Folder, [.. words, "--why", "practice"], cancellationToken);
            long started = Stopwatch.GetTimestamp();
            while (true)
            {
                (int actual, string body) = await site.SendAsync(method, path, person, method == "POST" ? Note : null, cancellationToken);
                if (actual == status)
                {
                    Check.Contains(sentence, body);
                    break;
                }

                Check.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2), $"the website returned {actual} after {string.Join(' ', words)}");
                await Task.Delay(40, cancellationToken);
            }

            Check.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2), "the switch took effect within two seconds");
            Check.Equal(200, (await site.SendAsync("GET", "/hello", null, null, cancellationToken)).Status);
            Check.Equal(200, (await site.SendAsync("GET", "/entry/42", null, null, cancellationToken)).Status);
            Check.Equal(200, (await site.SendAsync("GET", "/health", "ben", null, cancellationToken)).Status);
            if (words is ["keys", "off"])
            {
                Check.Equal(200, (await site.SendAsync("GET", "/hello", "sue", null, cancellationToken)).Status);
                long logged = Stopwatch.GetTimestamp();
                while (!(await site.LogAsync("WEB-0200", cancellationToken)).Any(static one =>
                    one.GetProperty("address").GetString() == "GET /health" && one.GetProperty("who").GetString() == ""))
                {
                    Check.True(Stopwatch.GetElapsedTime(logged) < TimeSpan.FromSeconds(2), "health also treats keys as signed out");
                    await Task.Delay(20, cancellationToken);
                }
            }

            await WaitForEventAsync(site, kind, cancellationToken);
        }

        IReadOnlyList<System.Text.Json.JsonElement> changes = await site.LogAsync("WEB-1100", cancellationToken);
        Check.SameItems(rows.Select(static row => string.Join(' ', row.Words) + ": practice"),
            changes.Select(static item => item.GetProperty("detail").GetString()));
        Check.True(changes.All(static item => item.GetProperty("who").GetString() == LogText.Clean(Environment.UserName)), "each change named the computer account");

        await using WebSite counted = await WebSite.OpenAsync(cancellationToken, settings: "copies = 1\nrequests_per_minute_network = 4\nlog_folder = records");
        await File.WriteAllTextAsync(Path.Combine(counted.Folder, "web.settings"), "log_folder = records\n", cancellationToken);
        await RunningSite.WaitAsync(() => new AgniWatch.Live.LiveFolder(Path.Combine(counted.Folder, "records")).ReadState() is not null, 10, "the first sign of life", cancellationToken);
        (int done, string told, _) = await CommandAsync(counted.Folder, ["read-only", "on", "--why", "test"], cancellationToken);
        Check.Equal(0, done);
        Check.Contains("The running website uses these settings.", told);
        int[] answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => (await counted.SendAsync("DELETE", "/hello", null, null, cancellationToken)).Status));
        Check.Equal((4, 4), (answers.Count(static one => one == 503), answers.Count(static one => one == 429)), "requests that a switch refuses are counted too");
    }

    [Test]
    private static async Task Networks_are_checked_in_the_request_and_health_stays_open(CancellationToken cancellationToken)
    {
        using Files files = new();
        await SetAsync(files.Root, ["block", "network", "10.0.0.9", "--why", "test"], cancellationToken);
        await SetAsync(files.Root, ["block", "network", "2001:db8:1:2::5", "--why", "test"], cancellationToken);
        KeptLog log = new();
        await using SwitchWatch watch = new(files.File, log, static _ => { });
        await watch.RefreshAsync(cancellationToken);

        Settings settings = new();
        Site site = WebSite.Usual;
        AddressBook book = AddressBook.Read(site, settings).Book;
        await using CopyPool copies = new(new StartOrder(site, "", files.Root, "none", []), log);
        using VisitorLimits limits = new(settings, TimeProvider.System, log);
        Pipeline pipeline = new(settings, book, new People(site.People), limits, copies, TestVitals.Of(book, log), new TrapAlarms(log), log, 80) { Switches = watch };
        (string? From, string Path, int Status)[] rows =
        [
            ("10.0.0.9", "/unknown", 403),
            (null, "/unknown", 403),
            ("::ffff:10.0.0.9", "/unknown", 403),
            ("10.0.0.10", "/unknown", 404),
            ("2001:db8:1:2:ffff::9", "/unknown", 403),
            ("2001:db8:1:3::9", "/unknown", 404),
            ("2001:db8:1:2::9", "/health", 200),
            ("10.0.0.9", "/health", 200),
        ];

        foreach ((string? from, string path, int status) in rows)
        {
            DefaultHttpContext context = Request(from, path);
            await pipeline.HandleAsync(context);
            Check.Equal(status, context.Response.StatusCode, from + path);
        }

        Check.Equal(4, log.Events.Count(static one => one.Kind == Events.SwitchNetworkRefused));
        await SetAsync(files.Root, ["unblock", "network", "2001:db8:1:2::/64", "--why", "test"], cancellationToken);
        await SetAsync(files.Root, ["unblock", "network", "::ffff:10.0.0.9", "--why", "test"], cancellationToken);
        await watch.RefreshAsync(cancellationToken);
        foreach (string from in new[] { "2001:db8:1:2::9", "10.0.0.9" })
        {
            DefaultHttpContext context = Request(from, "/unknown");
            await pipeline.HandleAsync(context);
            Check.Equal(404, context.Response.StatusCode);
        }
    }

    [Test]
    private static async Task Requests_cannot_pass_without_proof_of_the_switch_check(CancellationToken cancellationToken)
    {
        using Files files = new();
        KeptLog log = new();
        Settings settings = new();
        Site site = WebSite.Usual;
        AddressBook book = AddressBook.Read(site, settings).Book;
        await using CopyPool copies = new(new StartOrder(site, "", files.Root, "none", []), log);
        using VisitorLimits limits = new(settings, TimeProvider.System, log);
        foreach ((Checks? missing, int expected) in new (Checks?, int)[] { (null, 200), (Checks.Switches, 500) })
        {
            Pipeline pipeline = new(settings, book, new People(site.People), limits, copies, TestVitals.Of(book, log), new TrapAlarms(log), log, 80)
            {
                NewProof = () => new Proof(missing),
            };
            DefaultHttpContext context = Request("127.0.0.1", "/health");
            await pipeline.HandleAsync(context);
            Check.Equal(expected, context.Response.StatusCode);
        }

        Check.Equal("a check was left out", log.Events.Last().Detail);
    }

    [Test]
    private static async Task A_waiting_change_is_checked_again_before_it_runs(CancellationToken cancellationToken)
    {
        Site slow = WebSite.Usual with
        {
            Addresses = [.. WebSite.Usual.Addresses,
                new("POST", "/slow", SiteAddress.SignedIn, [], [new Field("greeting", Field.TextKind, 0, 200, false)], 0)],
        };
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, slow, "copies = 1");
        Task<(int Status, string Body)> first = site.SendAsync("POST", "/slow", "ann", null, cancellationToken);
        await Task.Delay(250, cancellationToken);
        Task<(int Status, string Body)> waiting = site.SendAsync("POST", "/slow", "ben", null, cancellationToken);
        LiveFolder live = new(Path.Combine(site.Folder, "logs"));
        long begin = Stopwatch.GetTimestamp();
        while (live.ReadState()?.Gauges.Any(static one => one.Name == "waiting line" && one.Now > 0) != true)
        {
            Check.True(Stopwatch.GetElapsedTime(begin) < TimeSpan.FromSeconds(3), "the change was waiting for a free copy");
            await Task.Delay(20, cancellationToken);
        }

        await SetAsync(site.Folder, ["read-only", "on", "--why", "practice"], cancellationToken);
        Check.Equal(200, (await first).Status);
        (int status, string body) = await waiting;
        Check.Equal(503, status);
        Check.Contains("read-only", body);
    }

    private static async Task WaitForEventAsync(WebSite site, string kind, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        while ((await site.LogAsync(kind, cancellationToken)).Count == 0)
        {
            Check.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(2), kind + " was not logged");
            await Task.Delay(20, cancellationToken);
        }
    }

    private static DefaultHttpContext Request(string? from, string path)
    {
        DefaultHttpContext context = new();
        context.Request.Method = "GET";
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Scheme = "http";
        context.Request.Headers.Host = "localhost:80";
        context.Request.Path = path;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
        context.Connection.RemoteIpAddress = from is null ? null : IPAddress.Parse(from);
        return context;
    }

    internal static async Task StartedOnceAsync(string root, string log)
    {
        string folder = Path.Combine(root, log);
        if (!File.Exists(Path.Combine(folder, "security.log")))
        {
            await using FileEventLog first = new(folder, "test");
        }
    }

    internal static async Task SetAsync(string root, string[] words, CancellationToken cancellationToken)
    {
        await StartedOnceAsync(root, Array.IndexOf(words, "--log") is >= 0 and var at ? words[at + 1] : LogPlace.Find(root).Folder ?? "logs");
        (int code, string output, string errors) = await CommandAsync(root, words, cancellationToken);
        Check.Equal(0, code, errors);
        Check.Contains("The switch was saved.", output);
    }

    private static async Task<(int Code, string Output, string Errors)> CommandAsync(string root, string[] words, CancellationToken cancellationToken, bool showTargets = false)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        using StringWriter errors = new(CultureInfo.InvariantCulture);
        int code = await SwitchCommand.RunAsync(words, root, output, errors, showTargets, cancellationToken);
        return (code, output.ToString(), errors.ToString());
    }
}
