using System.Globalization;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Live;
using AgniWeb.Tests.Front;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Unknown;

internal static class UnknownTests
{
    private const string Safe = """{"channel-version":"11.0","latest-release":"11.0.1","latest-runtime":"11.0.1","support-phase":"active","releases":[{"release-date":"2026-12-20","release-version":"11.0.1","security":false,"cve-list":[],"runtime":{"version":"11.0.1"}}]}""";

    private static readonly (string Name, string[] Words, string Good, int Code)[] Commands =
    [
        ("switch", ["switch"], "The running website uses these settings.", 0),
        ("now", ["now"], "The website works.", 0),
        ("slow", ["slow"], "No slow or failed requests are kept.", 1),
        ("parts", ["parts"], "", 0),
        ("dotnet", ["dotnet"], "is safe as far as known", 0),
        ("addresses", ["addresses"], "open to everybody.", 0),
        ("since", ["addresses", "--since", "older.json"], "No address changes.", 0),
        ("number", ["number", "BBBB-3333"], "is not in the log.", 1),
        ("person", ["person", "9"], "Nothing in the log about person 9", 1),
        ("refused", ["refused"], "Nothing was refused", 0),
        ("compare", ["compare"], "", 0),
        ("check", ["check"], "The log is whole", 0),
        ("incident", ["incident", "2020-01-01"], "First warning none", 0),
        ("month", ["month"], "Alarms none", 0),
        ("alarms", ["alarms"], "No saved alarms.", 1),
        ("trap", ["trap"], "No trap keys.", 0),
    ];

    private static readonly string[] All = [.. Commands.Select(static one => one.Name)];
    private static readonly string[] OfTheLog = ["number", "person", "refused", "compare", "check", "incident", "month"];
    private static readonly string[] OfTheState = ["switch", "now", "slow", "parts", "dotnet"];

    private static readonly (string Name, Func<Synthetic, Task> Harm, string[] Uses, string[] Reasons)[] Situations =
    [
        ("settings unreadable", static one => Closed(one.Settings), All, ["web.settings cannot be read"]),
        ("settings too large", static one => Write(one.Settings, "log_folder = records\n" + new string('#', 70_000)), All, ["web.settings is too large"]),
        ("settings are a folder", static one => { File.Delete(one.Settings); Directory.CreateDirectory(one.Settings); return Task.CompletedTask; }, All, ["web.settings cannot be read"]),
        ("settings link to nothing", static one => Link(one.Settings, move: false), All, ["web.settings is a link that leads nowhere"]),
        ("settings link to the file", static one => Link(one.Settings, move: true), [], []),
        ("settings name a missing folder", static one => Write(one.Settings, "log_folder = other\n"), All, ["No website was ever started here"]),
        ("settings name two folders", static one => Write(one.Settings, "log_folder = other\nlog_folder = records\n"), All, ["more than once"]),
        ("settings name a folder outside", static one => Write(one.Settings, "log_folder = ../records\n"), All, ["not allowed"]),
        ("wrong folder", static one => { File.Delete(one.Settings); return Task.CompletedTask; }, All, ["No website was ever started here"]),
        ("never started", static one => { Directory.Delete(one.Logs, recursive: true); return Task.CompletedTask; }, All, ["No website was ever started here"]),
        ("log missing", static one => { File.Delete(one.Log); return Task.CompletedTask; }, ["switch", .. OfTheLog], ["no security log"]),
        ("log unreadable", static one => Closed(one.Log), OfTheLog, []),
        ("log open to others", static one => Opened(one.Log), OfTheLog, []),
        ("log line changed", static one => { Synthetic.Change(one.Log, "WEB-0200", "WEB-0400"); return Task.CompletedTask; }, OfTheLog, []),
        ("log line cut", static one => File.AppendAllTextAsync(one.Log, "{\"time\":"), OfTheLog, []),
        ("older log missing", static one => { File.Delete(one.OlderLog); return Task.CompletedTask; }, OfTheLog, ["Older log files are not here"]),
        ("older log damaged", static one => { Synthetic.Change(one.OlderLog, "WEB-0200", "WEB-0400"); return Task.CompletedTask; }, OfTheLog, []),
        ("log lines from the future", static one => one.WriteAsync(one.Now.AddHours(1), "1.1", Events.Answered), OfTheLog, ["in the future"]),
        ("log empty", static one => Write(one.Log, ""), OfTheLog, []),
        ("log empty and alone", static one => { File.Delete(one.OlderLog); return Write(one.Log, ""); }, OfTheLog, ["The log is empty"]),
        ("state missing", static one => { File.Delete(one.State); return Task.CompletedTask; }, ["switch", "now", "slow", "parts"], ["cannot be seen", "has not left a sign of life"]),
        ("state damaged", static one => Write(one.State, "{"), OfTheState, ["is damaged"]),
        ("state old", static one => { one.Tell(one.Live with { Time = one.Now.AddMinutes(-1) }); return Task.CompletedTask; }, OfTheState, ["last sign of life"]),
        ("state from the future", static one => { one.Tell(one.Live with { Time = one.Now.AddHours(1) }); return Task.CompletedTask; }, OfTheState, ["in the future"]),
        ("state unreadable", static one => Closed(one.State), OfTheState, ["cannot be read"]),
        ("slow list missing", static one => { one.Tell(one.Live with { All = LiveCount.None with { Requests = 1, Failed = 1 } }); return Task.CompletedTask; }, ["slow", "~now"], ["slow.json"]),
        ("slow list damaged", static one => { one.Tell(Trace(one.Now)); return Write(one.Traces, "{"); }, ["slow", "number"], ["Where the time went is not known"]),
        ("slow list from the future", static one => { one.Tell(Trace(one.Now.AddHours(1))); return Task.CompletedTask; }, ["slow"], ["in the future"]),
        ("slow list unreadable", static one => { one.Tell(Trace(one.Now)); return Closed(one.Traces); }, ["slow", "number"], ["Where the time went is not known"]),
        ("addresses missing", static one => { File.Delete(one.Addresses); return Task.CompletedTask; }, ["addresses", "since"], []),
        ("addresses damaged", static one => Write(one.Addresses, "{"), ["addresses", "since"], []),
        ("switches damaged", static one => Write(one.Switches, "{"), ["switch"], ["could not be read"]),
        ("switches unreadable", static one => Closed(one.Switches), ["switch"], ["could not be read"]),
        ("traps damaged", static one => Private(one.Traps, "{"), ["trap"], ["Not listed: web.traps is damaged"]),
        ("traps unreadable", static async one => { await Private(one.Traps, "[]"); await Closed(one.Traps); }, ["trap"], ["Not listed: web.traps cannot be read"]),
        ("alarms damaged", static one => Write(one.Alarms, "{}\n"), ["alarms"], []),
        ("alarms unreadable", static one => Closed(one.Alarms), ["alarms"], []),
    ];

    [Test(TimeoutSeconds = 180)]
    private static async Task A_command_that_does_not_know_says_so(CancellationToken cancellationToken)
    {
        string[][] rows = await Task.WhenAll(Situations
            .Where(static row => !OperatingSystem.IsWindows() || !row.Name.Contains("unreadable", StringComparison.Ordinal)
                && !row.Name.Contains("open to others", StringComparison.Ordinal) && !row.Name.Contains("link", StringComparison.Ordinal))
            .Select(row => Task.Run(() => TryAsync(row, cancellationToken), cancellationToken)));
        string[] wrong = [.. rows.SelectMany(static one => one)];
        Check.True(wrong.Length == 0, $"{wrong.Length} wrong answers\n" + string.Join('\n', wrong));
    }

    [Test(TimeoutSeconds = 180)]
    private static async Task Commands_beside_a_running_website_do_not_guess(CancellationToken cancellationToken)
    {
        List<string> wrong = [];
        await using WebSite site = await WebSite.OpenAsync(cancellationToken, settings: "", prepare: static async root =>
        {
            await Write(Path.Combine(root, "web.settings"), "log_folder = records\ncopies = 2\n");
            foreach ((string logs, int days) in new[] { ("records", -2), ("records", -1), ("logs", -1) })
            {
                await using FileEventLog older = new(Path.Combine(root, logs), "1", new Synthetic.StillClock(DateTimeOffset.UtcNow.AddDays(days)));
                older.Write(new Happening(Events.Started));
                older.Write(new Happening(Events.Stopped));
            }

            foreach (string gone in Directory.GetFiles(Path.Combine(root, "records"), "security-*.log"))
            {
                File.Delete(gone);
            }
        });
        string records = Path.Combine(site.Folder, "records"), settings = Path.Combine(site.Folder, "web.settings");
        await RunningSite.WaitAsync(() => new LiveFolder(records).ReadState() is not null && File.Exists(Path.Combine(records, "live", "addresses.json")), 20, "the first sign of life", cancellationToken);
        string switches = Path.Combine(records, "switches", "switches.json");
        await RunningSite.WaitAsync(() => new LiveFolder(records).ReadState() is { SwitchesRead: true, LogRoom: true }, 10, "the website reads its switches and has room", cancellationToken);
        LogFile.MakeFolder(Path.Combine(records, "switches"));
        await Private(switches, "broken");
        await RunningSite.WaitAsync(() => new LiveFolder(records).ReadState() is { SwitchesRead: false }, 10, "the website cannot read its switches", cancellationToken);
        File.Delete(switches);
        await RunningSite.WaitAsync(() => new LiveFolder(records).ReadState() is { SwitchesRead: true }, 10, "the website reads its switches again", cancellationToken);
        string right = await File.ReadAllTextAsync(settings, cancellationToken);
        string addresses = Path.Combine(records, "live", "addresses.json"), listed = await File.ReadAllTextAsync(addresses, cancellationToken);
        string[][] commands = [["switch"], ["switch", "read-only", "on", "--why", "test"], ["attack"]];
        foreach ((string name, Func<Task> harm, Func<Task> repair, string[][] asked, string reason) in new (string, Func<Task>, Func<Task>, string[][], string)[]
        {
            ("settings unreadable", () => OperatingSystem.IsWindows() ? Write(settings, new string('#', 70_000)) : Closed(settings), () => Again(settings, right), commands, "web.settings"),
            ("settings too large", () => Write(settings, new string('#', 70_000)), () => Again(settings, right), commands, "web.settings is too large"),
            ("settings name a missing folder", () => Write(settings, "log_folder = other\n"), () => Again(settings, right), commands, "No website was ever started here"),
            ("addresses damaged", () => Write(addresses, "{"), () => Write(addresses, listed), [["attack"]], "is damaged"),
        })
        {
            await harm();
            foreach (string[] words in asked)
            {
                (int code, string text) = await AskAsync(site.Folder, words, TimeProvider.System, cancellationToken);
                if (code != 2 || !text.Contains(reason, StringComparison.Ordinal) || text.Contains("The switch was", StringComparison.Ordinal))
                {
                    wrong.Add($"{name}: {string.Join(' ', words)}: {code}: {OneLine(text)}");
                }
            }

            await repair();
        }

        foreach (string turn in new[] { "on", "off" })
        {
            (int code, string text) = await AskAsync(site.Folder, ["switch", "read-only", turn, "--why", "test"], TimeProvider.System, cancellationToken);
            if (code != 0 || !text.Contains("The running website uses these settings.", StringComparison.Ordinal))
            {
                wrong.Add($"nothing wrong: switch {turn}: {code}: {OneLine(text)}");
            }
        }

        (int found, string report) = await AskAsync(site.Folder, ["attack"], TimeProvider.System, cancellationToken);
        if (found != 0 || report.Contains("no problem was found.", StringComparison.Ordinal) || report.Contains("No key stands in", StringComparison.Ordinal)
            || !report.Contains("has gaps", StringComparison.Ordinal) || !report.Contains("Passed: security log", StringComparison.Ordinal))
        {
            wrong.Add($"older log missing: attack: {found}: {OneLine(report)}");
        }

        Check.True(wrong.Count == 0, $"{wrong.Count} wrong answers\n" + string.Join('\n', wrong));
    }

    private static async Task<string[]> TryAsync((string Name, Func<Synthetic, Task> Harm, string[] Uses, string[] Reasons) row, CancellationToken cancellationToken)
    {
        List<string> wrong = [];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using Synthetic whole = await Synthetic.MakeAsync(now, cancellationToken);
        using Synthetic harmed = await Synthetic.MakeAsync(now, cancellationToken);
        await row.Harm(harmed);
        foreach ((string name, string[] words, string good, int usual) in Commands)
        {
            (int before, string usually) = await AskAsync(whole, words, cancellationToken);
            (int code, string text) = await AskAsync(harmed, words, cancellationToken);
            if (before != usual || !OneLine(usually).Contains(good, StringComparison.Ordinal))
            {
                wrong.Add($"nothing wrong: {name}: {before}: {OneLine(usually)}");
            }

            if (row.Uses.Contains("~" + name))
            {
                continue;
            }

            if (row.Uses.Contains(name))
            {
                bool flat = good.Length > 0 && OneLine(text).Contains(good, StringComparison.Ordinal) && !row.Reasons.Contains("Where the time went is not known");
                bool silent = code <= 1 && !row.Reasons.Any(reason => text.Contains(reason, StringComparison.Ordinal));
                if (flat || silent)
                {
                    wrong.Add($"{row.Name}: {name}: {(flat ? "calls it good" : "gives no reason")}: {code}: {OneLine(text)}");
                }
            }
            else if (code != before || text != usually)
            {
                wrong.Add($"{row.Name}: {name}: does not answer as before: {code}: {OneLine(text)}");
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            foreach (string file in Directory.GetFiles(harmed.Root, "*", SearchOption.AllDirectories).Where(static file => new FileInfo(file).LinkTarget is null))
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        return [.. wrong];
    }

    private static Task<(int Code, string Text)> AskAsync(Synthetic place, string[] words, CancellationToken cancellationToken) =>
        AskAsync(place.Root, [.. words.Select(word => word == "older.json" ? Path.Combine(place.Logs, word) : word)], place.Clock, cancellationToken);

    private static async Task<(int Code, string Text)> AskAsync(string root, string[] words, TimeProvider time, CancellationToken cancellationToken)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        using StringReader yes = new("yes\n");
        int code = words[0] switch
        {
            "switch" => await SwitchCommand.RunAsync(words[1..], root, output, output, false, cancellationToken),
            "trap" => await TrapCommand.RunAsync(words, root, output, output, time, cancellationToken),
            "attack" => await Attack.RunAsync(root, null, yes, output, cancellationToken),
            _ => await AgniWatch.Tool.Program.RunAsync(words, root, output, output, time, static (_, _) => Task.FromResult(Safe), cancellationToken),
        };
        return (code, output.ToString());
    }

    private static LiveTrace Trace(DateTimeOffset at) => new("CCCC-4444", at, "GET /hello", 500, 1, []);

    private static Task Write(string path, string text) => File.WriteAllTextAsync(path, text);

    private static async Task Private(string path, string text)
    {
        await using FileStream file = LogFile.CreatePrivate(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None });
        await using StreamWriter writer = new(file);
        await writer.WriteAsync(text);
    }

    private static Task Again(string path, string text)
    {
        File.Delete(path);
        return Write(path, text);
    }

    private static Task Closed(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Synthetic.Close(path);
        }

        return Task.CompletedTask;
    }

    private static Task Opened(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Synthetic.Open(path);
        }

        return Task.CompletedTask;
    }

    private static Task Link(string path, bool move)
    {
        if (move)
        {
            File.Move(path, path + ".real");
        }
        else
        {
            File.Delete(path);
        }

        File.CreateSymbolicLink(path, path + ".real");
        return Task.CompletedTask;
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
