using AgniWatch.Dotnet;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

internal sealed record RuntimeCheck(DateTimeOffset Started, DotnetCheckResult? Result)
{
    public void Apply(LiveState state, Look look)
    {
        if (Result is not { } check || state.Started != Started || Started > state.Time || check.CheckedAt > state.Time
            || !DotnetList.TryParseVersion(state.Dotnet, out _, out string version) || check.Version != version)
        {
            return;
        }

        string source = check.FromCache ? "saved" : "fresh";
        string note = FormattableString.Invariant($".NET {version}, {check.CheckedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC ({source})");
        if (check.Status == DotnetStatus.UpdateNeeded)
        {
            look.OldDotnet = new(look.Now, note);
        }
        else if (check is { Status: DotnetStatus.Safe, FromCache: false, CheckDue: false, Problem.Length: 0 }
            && check.CheckedAt >= Started && look.Now - check.CheckedAt < DotnetCheck.CheckInterval)
        {
            look.SafeDotnet = new(check.CheckedAt, note);
        }
    }
}

internal sealed record Found(DateTimeOffset At, string Note = "", string Mark = "");

internal enum ReplyCheck { Unknown, Matched, Missing }

internal sealed class Look(DateTimeOffset now)
{
    public DateTimeOffset Now => now;
    public TimeSpan ClockObserved { get; set; }
    public TimeSpan Covered { get; set; }
    public bool VerifiedLog { get; init; }
    public DateTimeOffset? RecordedReply { get; set; }
    public bool LogWhole { get; init; }
    public LogCheck? LogCheck { get; set; }
    public ReplyCheck Replies { get; set; }

    public Found? Gone { get; set; }
    public Found? Silent { get; set; }
    public Found? LogTrouble { get; set; }
    public Found? Unlogged { get; set; }
    public Found? LiveTrouble { get; set; }
    public Found? ClockBack { get; set; }
    public Found? Sick { get; set; }
    public Found? OldDotnet { get; set; }
    public Found? NotSaved { get; set; }
    public Found? NotShown { get; set; }

    public bool Ended { get; set; }
    public DateTimeOffset? Activity { get; set; }
    public bool LiveRead { get; set; }
    public bool TimesFit { get; set; }
    public bool ClockJumped { get; init; }
    public DateTimeOffset? LastSuccessfulCheck { get; set; }
    public DateTimeOffset? SuccessfulVisitAfter { get; set; }
    public bool SwitchesRead { get; set; }
    public bool LogRoom { get; set; }
    public Found? SafeDotnet { get; set; }
    public string? VersionRecovery { get; set; }
    public bool Saved { get; set; }
    public bool HistoryRead { get; set; }
    public bool Shown { get; set; }
}
