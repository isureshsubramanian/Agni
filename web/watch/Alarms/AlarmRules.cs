namespace AgniWatch.Alarms;

internal sealed record AlarmRule(Func<Look, Found?> Opens, Func<Look, Alarm, bool> IsOver)
{
    public int[] EndLines { get; init; } = [];
    public TimeSpan? Memory { get; init; }
    public string ClosedAs { get; init; } = "";
    public Func<Look, string> StillSeen { get; init; } = static _ => "";
}

internal static class AlarmRules
{
    public static readonly TimeSpan ShortMemory = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LongMemory = TimeSpan.FromDays(7);
    private static readonly AlarmRule Calm = new(ByItsLines, static (look, alarm) =>
        look.LogWhole && look.Now - alarm.LowSince >= TimeSpan.FromSeconds(AlarmSurge.Window));
    private static readonly AlarmRule Short = Unseen(ShortMemory);
    private static readonly AlarmRule Long = Unseen(LongMemory);

    private static readonly Dictionary<int, AlarmRule> Table = new()
    {
        [Alarm.Down] = new(static look => look.Gone, static (look, _) => look.Life),
        [Alarm.Hung] = new(static look => look.Silent, static (look, _) => look.Life || look.Ended),
        [Alarm.Damaged] = new(static look => look.LogTrouble, ByAPerson) { ClosedAs = "log", StillSeen = static look => look.LogProblem },
        [Alarm.Quiet] = new(static look => look.Unlogged, ByAPerson) { ClosedAs = "answers", StillSeen = static look => look.StillUnlogged },
        [Alarm.Keys] = Calm,
        [Alarm.Addresses] = Calm,
        [Alarm.Unclear] = Calm,
        [Alarm.Limits] = Calm,
        [Alarm.Denied] = Calm,
        [Alarm.Foreign] = Calm,
        [Alarm.Copies] = Calm,
        [Alarm.Version] = new(ByItsLines, static (look, _) => look.VersionWell),
        [Alarm.Screen] = new(static look => look.NotShown, static (look, _) => look.Shown),
        [Alarm.File] = new(static look => look.NotSaved, static (look, _) => look.Saved),
        [Alarm.Live] = new(static look => look.LiveTrouble, static (look, _) => look.LiveRead),
        [Alarm.Clock] = new(static look => look.ClockBack, static (look, alarm) => look.TimesFit && IsForgotten(look, alarm, ShortMemory)) { Memory = ShortMemory },
        [Alarm.Dotnet] = new(static look => look.OldDotnet, static (look, _) => look.SafeDotnet),
        [Events.StartRefused.Number] = new(ByItsLines, ByLinesOnly) { EndLines = [Events.Started.Number] },
        [Events.LogNotWritten.Number] = new(ByItsLines, ByLinesOnly) { EndLines = [Events.LogResumed.Number, Events.Started.Number] },
        [Events.NotHealthy.Number] = new(static look => look.Sick, static (look, _) => look.Healthy) { EndLines = [Events.HealthyAgain.Number] },
        [Events.LogNearlyFull.Number] = new(ByItsLines, static (look, _) => look.LogRoom) { EndLines = [Events.LogDeleted.Number] },
        [Events.SwitchFileUnsafe.Number] = new(ByItsLines, static (look, _) => look.SwitchesRead) { EndLines = [Events.SwitchFileRestored.Number] },
        [Events.Crashed.Number] = Long,
        [Events.TrapUsed.Number] = Long,
        [Events.CopyRefused.Number] = Long,
        [Events.LogFileMissing.Number] = Long,
    };

    private static readonly ILookup<int, int> Ends = Table.SelectMany(static row => row.Value.EndLines, static (row, line) => (Line: line, row.Key))
        .ToLookup(static one => one.Line, static one => one.Key);

    public static IEnumerable<int> Keys => Table.Keys;

    public static AlarmRule Of(int key) => Table.GetValueOrDefault(key, Short);

    public static IEnumerable<int> EndedBy(int line) => Ends[line];

    public static int? KeyOf(string word) => Table.Where(row => row.Value.ClosedAs == word && word.Length > 0).Select(static row => (int?)row.Key).SingleOrDefault();

    private static Found? ByItsLines(Look look) => null;

    private static bool ByLinesOnly(Look look, Alarm alarm) => false;

    private static bool ByAPerson(Look look, Alarm alarm) => false;

    private static AlarmRule Unseen(TimeSpan memory) => new(ByItsLines, (look, alarm) => look.LogWhole && IsForgotten(look, alarm, memory)) { Memory = memory };

    private static bool IsForgotten(Look look, Alarm alarm, TimeSpan memory) => look.Now - alarm.Last >= memory && look.Watched >= ShortMemory;
}
