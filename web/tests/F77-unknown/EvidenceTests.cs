using System.Globalization;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Alarms;
using AgniWeb.Tests.Alarms;

namespace AgniWeb.Tests.Unknown;

internal static class EvidenceTests
{
    private const long Day = 86_400;
    private const string Clock = "the clock of this computer was set back";
    private const string Keys = "missing or wrong keys";
    private const string Log = "security log is damaged";
    private const string Live = "live file";
    private const string Saved = "alarm file was damaged";
    private const string NotSaved = "could not save its alarms";
    private const string NoSign = "no sign of life";

    private static readonly (string Name, EventKind? Kind, int Status, long Times)[] Lines =
    [
        ("no line", null, 0, 1), ("an answer", Events.Answered, 200, 1), ("a refusal", Events.NotSignedIn, 401, 100), ("a failure", Events.ProgramFailed, 500, 1),
    ];

    private static readonly (string Name, Func<Scene, Task> Trouble, string[] Told, string[] MayEnd)[] Rows =
    [
        .. Lines.SelectMany(static line => new (string, Func<Scene, Task>, string[], string[])[]
        {
            ("ahead and back, " + line.Name, one => AheadAsync(one, line, seen: true, restart: false), [Clock], [Clock]),
            ("ahead and back, then a restart, " + line.Name, one => AheadAsync(one, line, seen: true, restart: true), [Clock], [Clock]),
            ("ahead and back between two looks, " + line.Name, one => AheadAsync(one, line, seen: false, restart: false), line.Kind is null ? [] : [Clock], [Clock]),
            ("ahead and back while not watching, " + line.Name, static one => one.StopAsync(), line.Kind is null ? [] : [Clock], [Clock]),
        }),
        ("eight days ahead and back", static async one => { one.Place.Clock.Set(8 * Day); await one.LookAsync(4); one.Place.Clock.Set(-8 * Day); }, [Clock], [Clock]),
        ("ahead while keys are guessed", static async one => { one.Guess(400); await one.LookAsync(2); one.Place.Clock.Set(Day); await one.LookAsync(4); }, [Keys], []),
        ("behind", static one => { one.Place.Clock.Set(-Day); return Task.CompletedTask; }, [Clock], [Clock]),
        ("behind and right again", static async one => { one.Place.Clock.Set(-Day); await one.LookAsync(4); one.Place.Clock.Set(Day); }, [Clock], [Clock]),
        ("behind and a restart", static async one => { one.Place.Clock.Set(-Day); await one.RestartAsync(); }, [Clock], [Clock]),
        ("sleep", static one => { one.Place.Clock.Go(28_800); return Task.CompletedTask; }, [], []),
        ("sleep without a running timer", static one => { one.Place.Clock.Set(28_800); return Task.CompletedTask; }, [], []),
        .. new (string Name, Action<string> Harm)[]
        {
            ("line changed", static path => File.WriteAllText(path, File.ReadAllText(path).Replace("WEB-0410", "WEB-0200", StringComparison.Ordinal))),
            ("half a line", static path => File.AppendAllText(path, "{\"time\":")),
            ("missing", File.Delete),
            ("empty", static path => File.WriteAllText(path, "")),
            ("unreadable", static path => Close(path)),
        }.Select(static harm => ("log: " + harm.Name, (Func<Scene, Task>)(one => BreakAsync(one, one.Place.Security, harm.Harm, restart: false)), new[] { Log }, new[] { Log })),
        ("log: half a line right after guessed keys", static async one =>
        {
            one.Guess(400);
            await one.LookAsync(320);
            one.Screen.Messages.Clear();
            one.Guess(400);
            await BreakAsync(one, one.Place.Security, static path => File.AppendAllText(path, "{\"time\":"), restart: false);
        }, [Keys, Log], [Log]),
        .. new (string Name, bool Restart, Action<string> Harm, string Told)[]
        {
            ("damaged", false, static path => File.AppendAllText(path, "{}\n"), NotSaved),
            ("unreadable", false, static path => Close(path), NotSaved),
            ("damaged at a restart", true, static path => File.AppendAllText(path, "{}\n"), Saved),
            ("unreadable at a restart", true, static path => Close(path), Saved),
        }.Select(static harm => ("saved alarms: " + harm.Name, (Func<Scene, Task>)(one => BreakAsync(one, one.Place.AlarmFile, harm.Harm, harm.Restart)), new[] { harm.Told }, new[] { Saved, NotSaved })),
        .. new (string Name, Action<string> Harm, string[] Told)[]
        {
            ("damaged", static path => File.WriteAllText(path, "{"), [Live]),
            ("missing", File.Delete, []),
            ("unreadable", static path => Close(path), [Live]),
        }.SelectMany(static harm => new (string, Func<Scene, Task>, string[], string[])[]
        {
            ("live file: " + harm.Name, one => BreakAsync(one, one.Place.LiveFile, harm.Harm, restart: false), harm.Told, [Live]),
            ("live file of a dead website: " + harm.Name, async one => { await one.DieAsync(); await BreakAsync(one, one.Place.LiveFile, harm.Harm, restart: false); }, [NoSign], [Live]),
        }),
        ("a dead website and a restart", static async one => { await one.DieAsync(); await one.RestartAsync(); }, [NoSign], []),
        ("a dead website, ahead and back", static async one => { await one.DieAsync(); one.Place.Clock.Set(Day); await one.LookAsync(4); one.Place.Clock.Set(-Day); }, [NoSign, Clock], [Clock]),
        ("a silent log and an answer from the future", static async one =>
        {
            await AheadAsync(one, Lines[1], seen: false, restart: false);
            await one.LookAsync(8);
            one.Requests = 10;
            await one.LookAsync(14);
            await one.RestartAsync();
        }, [Clock, "did not appear"], [Clock]),
    ];

    [Test(TimeoutSeconds = 180)]
    private static async Task Alarms_open_and_end_only_with_evidence(CancellationToken cancellationToken)
    {
        string[][] found = await Task.WhenAll(Rows
            .Where(static row => !OperatingSystem.IsWindows() || !row.Name.Contains("unreadable", StringComparison.Ordinal))
            .Select(row => Task.Run(() => TryAsync(row, cancellationToken), cancellationToken)));
        string[] wrong = [.. found.SelectMany(static one => one)];
        Check.True(wrong.Length == 0, $"{wrong.Length} wrong alarms\n" + string.Join('\n', wrong));
    }

    private static async Task<string[]> TryAsync((string Name, Func<Scene, Task> Trouble, string[] Told, string[] MayEnd) row, CancellationToken cancellationToken)
    {
        List<string> wrong = [];
        await using Scene scene = new(cancellationToken);
        AlarmTests.Place place = scene.Place;
        place.Add(Events.Started);
        place.Add(Events.TrapUsed);
        place.Add(Events.SwitchFileUnsafe);
        await scene.LookAsync(8);
        scene.Screen.Startup.Clear();
        if (row.Name.Contains("while not watching", StringComparison.Ordinal))
        {
            await scene.StopAsync();
            (_, EventKind? kind, int status, long times) = Lines.Single(line => row.Name.EndsWith(line.Name, StringComparison.Ordinal));
            await AheadAsync(scene, ("", kind, status, times), seen: false, restart: false);
            await scene.RestartAsync();
        }
        else
        {
            await row.Trouble(scene);
        }

        await scene.LookAsync(8);
        List<string> messages = scene.Screen.Messages;
        void Expect(bool right, string what)
        {
            if (!right)
            {
                wrong.Add($"{row.Name}: {what}: {string.Join(" / ", messages.Select(static one => one.Length > 110 ? one[..110] : one))}");
            }
        }

        Expect(row.Told.All(part => messages.Any(one => one.Contains(part, StringComparison.Ordinal))), "the trouble is not told");
        Expect(!messages.Any(one => one.StartsWith("Over since", StringComparison.Ordinal) && !row.MayEnd.Any(part => one.Contains(part, StringComparison.Ordinal))), "an end is told without evidence");
        Expect(!scene.Alive || !messages.Any(static one => one.Contains("not running", StringComparison.Ordinal) || one.Contains(NoSign, StringComparison.Ordinal)), "a living website is called dead");
        Expect(!scene.Screen.Startup.Contains("No alarms are open."), "it says that no alarms are open");
        int before = messages.Count;
        scene.Guess(1000);
        await scene.LookAsync(2);
        Expect(messages.Skip(before).Any(static one => one.Contains(Keys, StringComparison.Ordinal) && !one.StartsWith("Over since", StringComparison.Ordinal)), "1,000 wrong keys give no alarm");
        await scene.LookAsync(310);
        Expect(messages.Skip(before).Any(static one => one.Contains(Keys, StringComparison.Ordinal) && one.StartsWith("Over since", StringComparison.Ordinal)), "the end of the wrong keys is not told");
        (IReadOnlyList<string> saved, bool damaged) = AlarmWatch.Read(place.Folder, place.Clock, false, cancellationToken);
        Expect(!damaged && saved.Any(static one => one.StartsWith("Open since", StringComparison.Ordinal) && one.Contains("trap key", StringComparison.Ordinal)), "the trap alarm is lost");
        Expect(!saved.Any(one => DateTimeOffset.Parse(one.AsSpan(one.IndexOf("since ", StringComparison.Ordinal) + 6, 19), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) > place.Clock.GetUtcNow()), "a saved alarm has a time in the future");
        return [.. wrong];
    }

    private static async Task AheadAsync(Scene scene, (string Name, EventKind? Kind, int Status, long Times) line, bool seen, bool restart)
    {
        scene.Place.Clock.Set(Day);
        await scene.LookAsync(seen ? 2 : 0);
        if (line.Kind is { } kind)
        {
            scene.Place.Add(kind, line.Status, line.Times);
        }

        await scene.LookAsync(seen ? 2 : 0);
        scene.Place.Clock.Set(-Day);
        if (restart)
        {
            await scene.RestartAsync();
        }
    }

    private static async Task BreakAsync(Scene scene, string path, Action<string> harm, bool restart)
    {
        byte[] whole = await File.ReadAllBytesAsync(path);
        bool alive = scene.Alive;
        scene.Alive = alive && path != scene.Place.LiveFile;
        harm(path);
        if (restart)
        {
            await scene.RestartAsync();
        }

        await scene.LookAsync(4);
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using (FileStream file = LogFile.CreatePrivate(path, new() { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.ReadWrite }))
        {
            file.Write(whole);
        }

        scene.Alive = alive;
    }

    private static void Close(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Synthetic.Close(path);
        }
    }

    private sealed class Scene : IAsyncDisposable
    {
        private readonly CancellationToken cancellationToken;
        private AlarmWatch? watch;

        public Scene(CancellationToken cancellationToken)
        {
            this.cancellationToken = cancellationToken;
            watch = Place.Watch(Screen);
        }

        public AlarmTests.Place Place { get; } = new();

        public AlarmTests.Screen Screen { get; } = new();

        public bool Alive { get; set; } = true;

        public long Requests { get; set; }

        public void Guess(long times) => Place.Add(Events.NotSignedIn, 401, times);

        public async Task LookAsync(int times)
        {
            for (int look = 0; look < times; look++)
            {
                Place.Clock.Go(2);
                if (Alive)
                {
                    Place.Live(requests: Requests);
                }

                if (watch is not null)
                {
                    await watch.PollAsync(cancellationToken);
                }
            }
        }

        public async Task DieAsync()
        {
            Alive = false;
            await LookAsync(8);
        }

        public async Task StopAsync()
        {
            if (watch is not null)
            {
                await watch.DisposeAsync();
                watch = null;
            }
        }

        public async Task RestartAsync()
        {
            await StopAsync();
            watch = Place.Watch(Screen);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            Place.Dispose();
        }
    }
}
