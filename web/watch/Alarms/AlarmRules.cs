namespace AgniWatch.Alarms;

internal sealed record AlarmRule(Func<Look, Found?> Opens, Func<Look, Alarm, bool> IsOver)
{
    public Func<Look, bool> AcceptEndLine { get; init; } = static _ => true;
    public int[] EndLines { get; init; } = [];
    public TimeSpan? RepeatWindow { get; init; }
    public string ClosedAs { get; init; } = "";
    public Func<Look, string> StillSeen { get; init; } = static _ => "";
}

internal static class AlarmRules
{
    public static readonly TimeSpan ShortMemory = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LongMemory = TimeSpan.FromDays(7);
    private static readonly AlarmRule Calm = new(ByItsLines, static (look, alarm) =>
        look.LogWhole && (!Alarm.Combined(alarm.Key) || look.Covered > TimeSpan.Zero)
            && look.Now - alarm.LowSince >= TimeSpan.FromSeconds(AlarmSurge.Window));
    private static readonly AlarmRule Short = Unseen(ShortMemory);
    private static readonly AlarmRule Long = Unseen(LongMemory);

    private static readonly Dictionary<int, AlarmRule> Table = new()
    {
        [Alarm.Down] = new(static look => look.Gone, static (look, alarm) => look.Activity > alarm.Last),
        [Alarm.Hung] = new(static look => look.Silent, static (look, alarm) => look.Activity > alarm.Last || look.Ended && look.Gone?.At >= alarm.Last),
        [Alarm.Damaged] = new(static look => look.LogTrouble, ByAPerson)
        {
            ClosedAs = "log",
            StillSeen = static look => look.LogCheck switch
            {
                { Problem.Length: > 0 } check => check.Problem,
                { Result: TailResult.Missing } => $"{LogFile.Name} is missing.",
                { MissingBeginning: true } => "Older security log files are missing and their deletion is not recorded. Check the start of the retained log.",
                { Result: TailResult.Whole, HasEntries: false } => "The security log is empty. There are no entries to verify.",
                { Result: TailResult.Whole, HasEntries: true } => "",
                _ => "The security log could not be verified. Check the log and try again.",
            },
        },
        [Alarm.Quiet] = new(static look => look.Unlogged, ByAPerson)
        {
            ClosedAs = "answers",
            StillSeen = static look => look.Replies switch
            {
                ReplyCheck.Matched => "",
                ReplyCheck.Missing => "The website reported replies in the last minute, and the security log still does not show them.",
                _ => "The current website reply counts cannot be checked against the security log. Check the live report and the log, then try again.",
            },
        },
        [Alarm.Keys] = Calm,
        [Alarm.Addresses] = Calm,
        [Alarm.Unclear] = Calm,
        [Alarm.Limits] = Calm,
        [Alarm.Denied] = Calm,
        [Alarm.Foreign] = Calm,
        [Alarm.Copies] = Calm,
        [Alarm.Version] = new(ByItsLines, static (look, _) => look.VersionRecovery is not null),
        [Alarm.Screen] = new(static look => look.NotShown, static (look, _) => look.Shown),
        [Alarm.File] = new(static look => look.NotSaved, static (look, _) => look.Saved && look.HistoryRead),
        [Alarm.Live] = new(static look => look.LiveTrouble, static (look, _) => look.LiveRead),
        [Alarm.Clock] = new(static look => look.ClockBack, static (look, alarm) =>
            look.TimesFit && look.Now - alarm.Last >= ShortMemory && look.ClockObserved >= ShortMemory),
        [Alarm.Dotnet] = new(static look => look.OldDotnet, static (look, alarm) => look.SafeDotnet?.At > alarm.Last),
        [Events.StartRefused.Number] = new(ByItsLines, ByLinesOnly) { EndLines = [Events.Started.Number] },
        [Events.LogNotWritten.Number] = new(ByItsLines, static (look, alarm) => look.VerifiedLog && look.RecordedReply > alarm.Last)
        {
            EndLines = [Events.LogResumed.Number],
            AcceptEndLine = static look => look.VerifiedLog,
        },
        [Events.NotHealthy.Number] = new(static look => look.Sick,
            static (look, alarm) => look.LastSuccessfulCheck > alarm.Last || look.SuccessfulVisitAfter >= alarm.Last)
        { EndLines = [Events.HealthyAgain.Number] },
        [Events.LogNearlyFull.Number] = new(ByItsLines, static (look, _) => look.LogRoom),
        [Events.SwitchFileUnsafe.Number] = new(ByItsLines, static (look, _) => look.SwitchesRead) { EndLines = [Events.SwitchFileRestored.Number] },
        [Events.CertificateRenewal.Number] = Certificate(Events.CertificateRenewed.Number),
        [Events.CertificateRefused.Number] = Certificate(Events.CertificateUsable.Number, Events.CertificateRenewed.Number),
        [Events.Crashed.Number] = Long,
        [Events.TrapUsed.Number] = Long,
        [Events.CopyRefused.Number] = Long,
        [Events.LogFileMissing.Number] = Long,
    };

    private static readonly ILookup<int, int> Ends = Table.SelectMany(static row => row.Value.EndLines, static (row, line) => (Line: line, row.Key))
        .ToLookup(static one => one.Line, static one => one.Key);

    public static IEnumerable<int> Applicable(AlarmBook book) => Table.Keys.Concat(
        book.Latest.Values.Where(static alarm => alarm.Open && !Table.ContainsKey(alarm.Key)).Select(static alarm => alarm.Key));

    public static AlarmRule Of(int key) => Table.GetValueOrDefault(key, Short);

    public static IEnumerable<int> EndedBy(int line) => Ends[line];

    public static int? KeyOf(string word) => Table.Where(row => row.Value.ClosedAs == word && word.Length > 0).Select(static row => (int?)row.Key).SingleOrDefault();

    private static Found? ByItsLines(Look look) => null;

    private static bool ByLinesOnly(Look look, Alarm alarm) => false;

    private static bool ByAPerson(Look look, Alarm alarm) => false;

    private static AlarmRule Certificate(params int[] endLines) => new(ByItsLines, ByLinesOnly)
    {
        EndLines = endLines,
        AcceptEndLine = static look => look.VerifiedLog && look.ClockBack is null && !look.ClockJumped,
    };

    private static AlarmRule Unseen(TimeSpan window) =>
        new(ByItsLines, (look, alarm) => look.Covered > TimeSpan.Zero && alarm.Covered >= window) { RepeatWindow = window };
}
