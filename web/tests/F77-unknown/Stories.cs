using AgniWatch;
using AgniWatch.Alarms;

namespace AgniWeb.Tests.Unknown;

internal static class Stories
{
    private const long Day = 86_400;
    private const string Quiet = "did not appear in the security log";
    private const string Down = "cannot confirm that the website is running";
    private const string Stopped = "A website stop was recorded";
    private const string Hung = "No recent sign of progress";
    private const string Damaged = "security log is damaged";
    private const string Keys = "missing or wrong keys";
    private const string Crash = "The website crashed";
    private const string Trap = "trap key";

    private static readonly (string Name, Func<Scene, Task> Play, string[] AnyTold, string[] NeverOver, string[] MustEnd, string[] NeverSaid)[] Rows =
    [
        .. new (string Name, Func<Scene, Task> End)[]
        {
            ("killed", static one => { one.Alive = false; return Task.CompletedTask; }),
            ("stopped", static one => { one.Alive = false; one.Place.Add(Events.Stopped); one.Tell(stopped: true); return Task.CompletedTask; }),
            ("crashed", static one => { one.Alive = false; one.Place.Add(Events.Crashed); return Task.CompletedTask; }),
        }.SelectMany(static end => new (string Name, Func<Scene, Func<Task>, Task> Around)[]
        {
            ("plain", static async (one, die) => { await die(); await one.LookAsync(25); }),
            ("ahead, dies, back", static async (one, die) => { one.Place.Clock.Set(Day); await one.LookAsync(8); await die(); await one.LookAsync(25); one.Place.Clock.Set(-Day); await one.LookAsync(25); }),
            ("ahead, dies, back at once", static async (one, die) => { one.Place.Clock.Set(Day); await one.LookAsync(8); await die(); await one.LookAsync(1); one.Place.Clock.Set(-Day); await one.LookAsync(25); }),
            ("ahead, back, dies at once", static async (one, die) => { one.Place.Clock.Set(Day); await one.LookAsync(8); one.Place.Clock.Set(-Day); await die(); await one.LookAsync(25); }),
            ("dies, ahead, back", static async (one, die) => { await die(); await one.LookAsync(25); one.Place.Clock.Set(Day); await one.LookAsync(25); one.Place.Clock.Set(-Day); await one.LookAsync(25); }),
            ("behind, dies", static async (one, die) => { one.Place.Clock.Set(-Day); await die(); await one.LookAsync(25); }),
            ("ahead, dies, back, restart", static async (one, die) => { one.Place.Clock.Set(Day); await one.LookAsync(8); await die(); await one.LookAsync(25); one.Place.Clock.Set(-Day); await one.RestartAsync(); await one.LookAsync(25); }),
            ("dies while not watching, ahead", static async (one, die) => { await one.StopAsync(); one.Place.Clock.Set(Day); one.Tell(); await die(); one.Place.Clock.Set(-Day); await one.RestartAsync(); await one.LookAsync(25); }),
            ("dies during sleep", static async (one, die) => { await die(); one.Place.Clock.Go(28_800); await one.LookAsync(25); }),
            ("live file broken, dies", static async (one, die) => { Break(one); await one.LookAsync(3); await die(); Break(one); await one.LookAsync(40); }),
            ("live file missing, dies", static async (one, die) => { one.Alive = false; File.Delete(one.Place.LiveFile); await one.LookAsync(2); await die(); File.Delete(one.Place.LiveFile); await one.LookAsync(40); }),
        }.Where(around => end.Name != "killed" || around.Name != "live file broken, dies").SelectMany(around => new[]
        {
            (end.Name + ", " + around.Name, (Func<Scene, Task>)(one => around.Around(one, () => end.End(one))), new[] { Down, Stopped, Hung, Crash }, new[] { Down, Stopped, Hung }, Array.Empty<string>(), Array.Empty<string>()),
            (end.Name + ", " + around.Name + ", starts again", async one => { await around.Around(one, () => end.End(one)); await one.StartSiteAsync(); await one.LookAsync(30); }, [Down, Stopped, Hung, Crash], [], [Down, Stopped, Hung], []),
        })),
        ("quiet log, then back", static async one => { one.Place.Clock.Set(Day); await one.LookAsync(8); await one.SilentAsync(30); one.Place.Clock.Set(-Day); await one.SilentAsync(5, 0); await one.LookAsync(10); }, [Quiet], [Quiet], [], []),
        ("quiet log, still replying, then back", static async one => { one.Place.Clock.Set(Day); one.Place.Add(Events.Answered, 200); await one.LookAsync(1); await one.SilentAsync(30); one.Place.Clock.Set(-Day); await one.SilentAsync(30); }, [Quiet], [Quiet], [], []),
        ("quiet log, site began ahead, then back", static async one => { one.Place.Clock.Set(Day); await one.StartSiteAsync(); await one.LookAsync(8); one.Place.Clock.Set(-Day); await one.LookAsync(10); await one.SilentAsync(30); await one.RestartAsync(); await one.LookAsync(15); }, [Quiet], [Quiet], [], []),
        ("quiet log, site starts again unlogged", static async one => { await one.SilentAsync(30); one.Started = one.Place.Clock.GetUtcNow(); one.Requests = 0; await one.SilentAsync(30); }, [Quiet], [Quiet], [], []),
        ("one later reply leaves a gap", static async one => { await one.SilentAsync(30); one.Place.Add(Events.Answered, 200); await one.LookAsync(5); await one.CommandAsync("alarms", "close", "answers", "--why", "looked at it"); }, [Quiet], [Quiet], [], []),
        ("quiet log ends after a group arrives", static async one => { await one.SilentAsync(30); one.Place.Add(Events.Answered, 200, one.Requests); await one.LookAsync(5); await one.CommandAsync("alarms", "close", "answers", "--why", "looked at it"); }, [Quiet], [], [Quiet], []),
        ("keys guessed on while ahead and back", static async one => { await one.GuessAsync(40); one.Place.Clock.Set(Day); await one.GuessAsync(40); one.Place.Clock.Set(-Day); await one.GuessAsync(200); }, [Keys], [Keys], [], []),
        ("keys guessed on while behind", static async one => { await one.GuessAsync(40); one.Place.Clock.Set(-Day); await one.GuessAsync(200); }, [Keys], [Keys], [], []),
        ("keys guessed on during restarts", static async one => { await one.GuessAsync(40); one.Place.Clock.Set(Day); await one.GuessAsync(5); one.Place.Clock.Set(-Day); await one.RestartAsync(); await one.GuessAsync(200); }, [Keys], [Keys], [], []),
        ("not healthy, ahead and back", static async one => { one.Healthy = false; one.Place.Clock.Set(Day); one.Place.Add(Events.NotHealthy); await one.LookAsync(10); one.Place.Clock.Set(-Day); await one.LookAsync(30); }, ["its own visit"], ["its own visit"], [], []),
        ("log space, ahead and back", static async one => { one.Place.Clock.Set(Day); one.Place.Add(Events.Started); one.Place.Add(Events.LogNearlyFull); await one.LookAsync(10); one.Place.Clock.Set(-Day); await one.LookAsync(60); }, ["nearly used up"], ["nearly used up"], [], []),
        ("log replaced by another whole log", static async one => { one.Place.ResetChain(); File.Delete(one.Place.Security); one.Place.Add(Events.Started); one.Place.Add(Events.Answered, 200); one.Place.Add(Events.Answered, 200); one.Place.Add(Events.Answered, 200); await one.LookAsync(10); }, [Damaged], [Damaged], [], []),
        ("saved alarms deleted while watching", static async one => { File.Delete(one.Place.AlarmFile); await one.LookAsync(10); }, [], [], [], []),
        ("saved alarms folder deleted while watching", static async one => { Directory.Delete(Path.GetDirectoryName(one.Place.AlarmFile) ?? "", true); await one.LookAsync(10); }, [], [], [], []),
        ("log flows, live file never seen", static async one => { await one.StopAsync(); one.Alive = false; File.Delete(one.Place.LiveFile); await one.RestartAsync(); for (int at = 0; at < 20; at++) { one.Place.Add(Events.Answered, 200); await one.LookAsync(1); } }, [], [], [], [Down]),
        ("dies and every look is slow", static async one => { one.Alive = false; for (int at = 0; at < 40; at++) { one.Place.Clock.Go(12); await one.LookAsync(1); } }, [Hung], [], [], []),
        ("quiet website", static async one => { for (int at = 0; at < 3000; at++) { if (at % 7 == 0) { one.Requests++; one.Place.Add(Events.Answered, 200); } await one.LookAsync(1); } }, [], [], [], [Down, Hung, Quiet, Keys, Damaged, "clock of this computer", "live file"]),
    ];

    public static async Task<string[]> TryAllAsync(CancellationToken cancellationToken)
    {
        string[][] found = await Task.WhenAll(Rows.Where(static row => !OperatingSystem.IsWindows() || !row.Name.Contains("deleted while watching", StringComparison.Ordinal))
            .Select(row => Task.Run(() => TryAsync(row, cancellationToken), cancellationToken)));
        return [.. found.SelectMany(static one => one)];
    }

    private static async Task<string[]> TryAsync((string Name, Func<Scene, Task> Play, string[] AnyTold, string[] NeverOver, string[] MustEnd, string[] NeverSaid) row, CancellationToken cancellationToken)
    {
        List<string> wrong = [];
        await using Scene scene = new(cancellationToken);
        scene.Place.Add(Events.Started);
        scene.Place.Add(Events.TrapUsed);
        await scene.LookAsync(8);
        scene.Screen.Startup.Clear();
        int from = scene.Screen.Messages.Count;
        try
        {
            await row.Play(scene);
        }
        catch (IOException problem)
        {
            wrong.Add(row.Name + ": " + problem);
        }

        List<string> told = [.. scene.Screen.Messages.Skip(from)];
        string all = string.Join("\n      ", told.Concat(scene.Screen.Startup));
        bool Has(string one, bool over) => told.Any(text => text.Contains(one, StringComparison.Ordinal)
            && (text.StartsWith("Over since", StringComparison.Ordinal) || text.StartsWith("Repeat group ended", StringComparison.Ordinal)) == over);
        if (row.AnyTold.Length > 0 && !row.AnyTold.Any(one => Has(one, false)))
        {
            wrong.Add($"{row.Name}: NOT TOLD\n      {all}");
        }

        if (row.NeverOver.Any(one => Has(one, true)))
        {
            wrong.Add($"{row.Name}: ENDED WITHOUT EVIDENCE\n      {all}");
        }

        IReadOnlyList<string> saved = AlarmWatch.Read(scene.Place.Folder, scene.Place.Clock, false, cancellationToken).Alarms;
        if (row.MustEnd.Any(one => saved.Any(text => text.StartsWith("Open since", StringComparison.Ordinal) && text.Contains(one, StringComparison.Ordinal))))
        {
            wrong.Add($"{row.Name}: DOES NOT END\n      {all}");
        }

        if (row.NeverSaid.Any(one => told.Concat(scene.Screen.Startup).Any(text => text.Contains(one, StringComparison.Ordinal))))
        {
            wrong.Add($"{row.Name}: SAID\n      {all}");
        }

        if (!saved.Any(static one => one.StartsWith("Open since", StringComparison.Ordinal) && one.Contains(Trap, StringComparison.Ordinal))
            && !told.Any(static one => one.Contains("alarm file", StringComparison.Ordinal) || one.Contains("save its alarms", StringComparison.Ordinal)))
        {
            wrong.Add($"{row.Name}: OPEN TRAP ALARM IS LOST SILENTLY\n      {all}\n      saved: {string.Join(" / ", saved)}");
        }

        return [.. wrong];
    }

    private static void Break(Scene scene)
    {
        scene.Broken = true;
        File.WriteAllText(scene.Place.LiveFile, "{");
    }
}
