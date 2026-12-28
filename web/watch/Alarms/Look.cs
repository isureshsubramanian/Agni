namespace AgniWatch.Alarms;

internal sealed record Found(DateTimeOffset At, string Note = "", string Mark = "");

internal sealed class Look(DateTimeOffset now)
{
    public DateTimeOffset Now => now;
    public TimeSpan Watched { get; init; }
    public bool LogWhole { get; init; }
    public string LogProblem { get; set; } = "";
    public string StillUnlogged { get; set; } = "";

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
    public bool Life { get; set; }
    public bool LiveRead { get; set; }
    public bool TimesFit { get; set; }
    public bool Healthy { get; set; }
    public bool SwitchesRead { get; set; }
    public bool LogRoom { get; set; }
    public bool SafeDotnet { get; set; }
    public bool VersionWell { get; set; }
    public bool Saved { get; set; }
    public bool Shown { get; set; }
}
