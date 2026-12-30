using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Alarms;
using AgniWeb.Tests.Alarms;

namespace AgniWeb.Tests.Unknown;

internal static class EndingTests
{
    private const long Day = 86_400;
    private const string SiteStart = "website restarted";
    private const string LiveFile = "live file";
    private const string SavedFile = "saved alarms";

    private static readonly (string Text, Func<Scene, Task> Open, Func<Scene, Task> End, string[] Skip)[] Alarms =
    [
        ("cannot confirm that the website is running", static async one => { one.StopSite(); await one.LookAsync(20); }, static one => one.StartSiteAsync(), [SiteStart]),
        ("No recent sign of progress", static one => one.DieAsync(), static one => one.StartSiteAsync(), [SiteStart]),
        ("security log is damaged", static one => one.BreakAsync(one.Place.Security, static path => File.AppendAllText(path, "{")), static one => CloseAsync(one, "log"), []),
        ("did not appear in the security log", static one => one.SilentAsync(14), static async one => { await one.LookAsync(40); await CloseAsync(one, "answers"); }, []),
        .. new (EventKind Kind, string Text)[]
        {
            (Events.NotSignedIn, "missing or wrong keys"), (Events.NoSuchAddress, "unknown addresses"), (Events.RequestNotClear, "Many unclear requests"),
            (Events.LimitReached, "limits were reached"), (Events.NotAllowed, "were not allowed"), (Events.OtherWebsite, "come from another website"), (Events.CopyEnded, "Many copies"),
        }.Select(static row => (row.Text, (Func<Scene, Task>)(one => HappenAsync(one, row.Kind, 400)), (Func<Scene, Task>)(static one => one.LookAsync(320)), Array.Empty<string>())),
        ("requests fail with the new version", static async one =>
        {
            one.Place.Add(Events.Answered, 200, 100);
            one.Place.Version = "two";
            one.Place.Add(Events.Started);
            one.Place.Add(Events.ProgramFailed, 500, 60);
            one.Place.Add(Events.Answered, 200, 300);
            await one.LookAsync(1);
        }, static one => HappenAsync(one, Events.Answered, 300), []),
        ("could not show an alarm", static async one => { one.Screen.Fails = true; await HappenAsync(one, Events.CopyRefused, 1); }, static async one => { one.Screen.Fails = false; await one.LookAsync(3); }, []),
        ("could not save its alarms", static async one =>
        {
            Close(one.Place.AlarmFile);
            await one.LookAsync(3);
        }, static async one => { Reopen(one.Place.AlarmFile); await one.LookAsync(3); }, [SavedFile, "watcher restarted", "ahead and back, watcher restarted", "ahead while not watching"]),
        ("could not read the website's live file", static async one => { one.Alive = false; File.WriteAllText(one.Place.LiveFile, "{"); await one.LookAsync(2); }, static async one => { one.Alive = true; await one.LookAsync(3); }, [SiteStart, LiveFile]),
        ("Record times disagree with the computer clock", static async one => { one.Place.Clock.Set(Day); await one.LookAsync(2); one.Place.Clock.Set(-Day); await one.LookAsync(2); }, static async one =>
        {
            await one.LookAsync(151, 12);
            await one.LookAsync(1, recordReply: true);
        }, []),
        ("The .NET inside the website", static async one => { one.OldDotnet = true; await one.LookAsync(3, 1800); }, static async one =>
        {
            if (one.Started > one.Place.Clock.GetUtcNow())
            {
                await one.StartSiteAsync();
            }

            one.OldDotnet = false;
            await one.LookAsync(5, 1800);
        }, []),
        (Say(Events.StartRefused), static one => HappenAsync(one, Events.StartRefused, 1), static one => HappenAsync(one, Events.Started, 1), [SiteStart]),
        (Say(Events.LogNotWritten), static one => HappenAsync(one, Events.LogNotWritten, 1), static async one => { one.Place.Add(Events.LogResumed, times: null); await one.LookAsync(2); }, []),
        (Say(Events.NotHealthy), static async one => { one.Healthy = false; await HappenAsync(one, Events.NotHealthy, 1); }, static async one => { one.Healthy = one.Visited = true; await one.LookAsync(2); }, []),
        (Say(Events.LogNearlyFull), static async one =>
        {
            await HappenAsync(one, Events.LogNearlyFull, 1);
            await one.LookAsync(40);
            await HappenAsync(one, Events.LogDeleted, 1);
        }, static async one => { one.Fine = true; await one.LookAsync(2); }, []),
        (Say(Events.LogNearlyFull), static async one => { await HappenAsync(one, Events.LogNearlyFull, 1); await one.LookAsync(40); }, static async one => { one.Fine = true; await one.LookAsync(2); }, []),
        (Say(Events.SwitchFileUnsafe), static async one => { await HappenAsync(one, Events.SwitchFileUnsafe, 1); await one.LookAsync(40); }, static one => HappenAsync(one, Events.SwitchFileRestored, 1), []),
        (Say(Events.SwitchFileUnsafe), static async one => { await HappenAsync(one, Events.SwitchFileUnsafe, 1); await one.LookAsync(40); }, static async one => { one.Fine = true; await one.LookAsync(2); }, []),
        .. new (EventKind Kind, string Text, long Memory)[]
        {
            (Events.LogInterrupted, Say(Events.LogInterrupted), 1_800),
            (Events.ProgramFailed, Say(Events.ProgramFailed), 1_800), (Events.DotnetUpdateNeeded, Say(Events.DotnetUpdateNeeded), 1_800),
            (new(7_777, "a new alarm", Weight.Alarm), "wrote alarm WEB-7777", 1_800), (new(123_456, "a strange alarm", Weight.Alarm), "alarm this watcher does not know", 1_800),
            (Events.Crashed, Say(Events.Crashed), 7 * Day), (Events.TrapUsed, Say(Events.TrapUsed), 7 * Day), (Events.CopyRefused, Say(Events.CopyRefused), 7 * Day), (Events.LogFileMissing, Say(Events.LogFileMissing), 7 * Day),
        }.Select(static row => (row.Text, (Func<Scene, Task>)(one => HappenAsync(one, row.Kind, 1)), (Func<Scene, Task>)(one => one.LookAsync(10, row.Memory / 5, recordReply: true)), Array.Empty<string>())),
    ];

    private static readonly (string Name, Func<Scene, Task> Happen)[] WrongEnds =
    [
        ("nothing", static one => Task.CompletedTask),
        ("ahead and back", static async one => { one.Place.Clock.Set(Day); await one.LookAsync(4); one.Place.Clock.Set(-Day); }),
        ("ahead", static one => { one.Place.Clock.Set(Day); return Task.CompletedTask; }),
        ("behind", static one => { one.Place.Clock.Set(-Day); return Task.CompletedTask; }),
        ("sleep", static one => { one.Place.Clock.Set(28_800); return Task.CompletedTask; }),
        ("watcher restarted", static one => one.RestartAsync()),
        ("ahead and back, watcher restarted", static async one => { one.Place.Clock.Set(Day); await one.LookAsync(4); await one.StopAsync(); one.Place.Clock.Set(-Day); await one.RestartAsync(); }),
        ("ahead while not watching", static async one => { await one.StopAsync(); one.Place.Clock.Set(Day); await one.RestartAsync(); }),
        (SiteStart, static async one => { one.StopSite(); await one.LookAsync(3); await one.StartSiteAsync(); await one.LookAsync(40); }),
        (LiveFile + " missing, then back", static one => one.BreakAsync(one.Place.LiveFile, File.Delete)),
        (LiveFile + " damaged, then repaired", static one => one.BreakAsync(one.Place.LiveFile, static path => File.WriteAllText(path, "{"))),
        ("log missing, then back", static one => one.BreakAsync(one.Place.Security, File.Delete)),
        ("log damaged, then repaired", static one => one.BreakAsync(one.Place.Security, static path => File.WriteAllText(path, "x" + File.ReadAllText(path)))),
        ("half a line, then repaired", static one => one.BreakAsync(one.Place.Security, static path => File.AppendAllText(path, "{"))),
        ("log replaced", static async one =>
        {
            using AlarmTests.Place other = new();
            other.Add(Events.LogContinues);
            File.Copy(other.Security, one.Place.Security, overwrite: true);
            await one.LookAsync(4);
        }),
        (SavedFile + " unreadable, then repaired", static one => one.BreakAsync(one.Place.AlarmFile, static path => Close(path))),
        (SavedFile + " unreadable at a restart, then repaired", static one => one.BreakAsync(one.Place.AlarmFile, static path => Close(path), restart: true)),
        ("looks far apart", static one => one.LookAsync(10, 14)),
    ];

    [Test(TimeoutSeconds = 300)]
    private static async Task Every_alarm_ends_only_by_its_own_end(CancellationToken cancellationToken)
    {
        var rows = Alarms.SelectMany(static _ => WrongEnds, static (alarm, wrong) => (Alarm: alarm, Wrong: wrong))
            .Where(static row => !row.Alarm.Skip.Any(skip => row.Wrong.Name.StartsWith(skip, StringComparison.Ordinal)))
            .Where(static row => !OperatingSystem.IsWindows() || !row.Wrong.Name.Contains("unreadable", StringComparison.Ordinal) && !row.Alarm.Text.Contains("could not save", StringComparison.Ordinal))
            .ToArray();
        string?[] found = new string?[rows.Length];
        await Parallel.ForAsync(0, rows.Length, cancellationToken, async (index, stop) =>
        {
            found[index] = await TryAsync(rows[index].Alarm, rows[index].Wrong, stop);
        });
        string[] wrong = [.. found.OfType<string>(), .. await Stories.TryAllAsync(cancellationToken)];
        Check.True(wrong.Length == 0, $"{wrong.Length} rows wrong\n" + string.Join('\n', wrong));
    }

    private static async Task<string?> TryAsync((string Text, Func<Scene, Task> Open, Func<Scene, Task> End, string[] Skip) alarm, (string Name, Func<Scene, Task> Happen) wrong, CancellationToken cancellationToken)
    {
        await using Scene scene = new(cancellationToken);
        scene.Place.Add(Events.Started);
        await scene.LookAsync(8);
        await alarm.Open(scene);
        string row = alarm.Text + " x " + wrong.Name;
        if (!Said(scene, alarm.Text, over: false, cancellationToken))
        {
            return $"{row}: DOES NOT OPEN: {string.Join(" / ", scene.Screen.Messages)}";
        }

        byte[]? original = wrong.Name == "log replaced"
            ? await File.ReadAllBytesAsync(scene.Place.Security, cancellationToken) : null;
        await wrong.Happen(scene);
        await scene.LookAsync(8);
        if (Said(scene, alarm.Text, over: true, cancellationToken))
        {
            return $"{row}: ENDS WRONGLY: {string.Join(" / ", scene.Screen.Messages)}";
        }

        if (original is not null && alarm.Text == "security log is damaged")
        {
            (int code, string text) = await scene.CommandAsync("alarms", "close", "log", "--why", "looked at it");
            if (code != 1 || !text.Contains("deletion is not recorded", StringComparison.Ordinal)
                || Said(scene, alarm.Text, over: true, cancellationToken))
            {
                return $"{row}: a replacement with no verifiable beginning must keep the alarm open: {text}";
            }
        }

        if (original is not null)
        {
            await File.WriteAllBytesAsync(scene.Place.Security, original, cancellationToken);
            await scene.LookAsync(3);
        }

        await alarm.End(scene);
        await scene.LookAsync(3);
        return Said(scene, alarm.Text, over: true, cancellationToken) ? null : $"{row}: DOES NOT END: {string.Join(" / ", scene.Screen.Messages)}";
    }

    private static bool Said(Scene scene, string text, bool over, CancellationToken cancellationToken) =>
        scene.Screen.Messages.Concat(AlarmWatch.Read(scene.Place.Folder, scene.Place.Clock, false, cancellationToken).Alarms)
            .Any(one => one.Contains(text, StringComparison.Ordinal) && (one.StartsWith("Over since", StringComparison.Ordinal)
                || one.StartsWith("Repeat group ended", StringComparison.Ordinal) || one.StartsWith("Closed", StringComparison.Ordinal)) == over);

    private static async Task HappenAsync(Scene scene, EventKind kind, long times)
    {
        if (kind == Events.LogInterrupted)
        {
            File.AppendAllText(scene.Place.Security, "{!\n");
            string detail;
            using (FileStream log = LogFile.OpenRead(scene.Place.Security))
            {
                detail = LogChain.Scan(log).DamageDetail ?? throw new InvalidOperationException("Missing interrupted line");
            }

            scene.Place.Add(kind, detail: detail);
        }
        else
        {
            scene.Place.Add(kind, kind == Events.Answered ? 200 : 0, times);
        }

        await scene.LookAsync(2);
    }

    private static async Task CloseAsync(Scene scene, string which) => await scene.CommandAsync("alarms", "close", which, "--why", "looked at it");

    private static string Say(EventKind kind) => char.ToUpperInvariant(kind.Meaning[0]) + kind.Meaning[1..];

    private static void Close(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Synthetic.Close(path);
        }
    }

    private static void Reopen(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
