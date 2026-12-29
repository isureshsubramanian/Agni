namespace AgniWatch.Alarms;

internal sealed record Found(DateTimeOffset At, string Note = "", string Mark = "");

internal enum ReplyCheck { Unknown, Matched, Missing }

internal sealed class Look(DateTimeOffset now)
{
    public DateTimeOffset Now => now;
    public TimeSpan Watched { get; init; }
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
    public DateTimeOffset? LastSuccessfulCheck { get; set; }
    public DateTimeOffset? SuccessfulVisitAfter { get; set; }
    public bool SwitchesRead { get; set; }
    public bool LogRoom { get; set; }
    public bool SafeDotnet { get; set; }
    public string? VersionRecovery { get; set; }
    public bool Saved { get; set; }
    public bool Shown { get; set; }
}
