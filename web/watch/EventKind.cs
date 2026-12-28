namespace AgniWatch;

public enum Weight
{
    Info,
    Notice,
    Warning,
    Alarm,
}

public sealed record EventKind(int Number, string Meaning, Weight Weight);

public static class Events
{
    public static EventKind Started { get; } = new(100, "the program started", Weight.Info);
    public static EventKind StartRefused { get; } = new(101, "the start was refused", Weight.Alarm);
    public static EventKind Stopped { get; } = new(102, "the program stopped", Weight.Info);
    public static EventKind Answered { get; } = new(200, "a request was answered", Weight.Info);
    public static EventKind VisitorLeft { get; } = new(201, "the visitor left before the answer", Weight.Notice);
    public static EventKind RequestNotClear { get; } = new(300, "a request was not clear and was refused", Weight.Warning);
    public static EventKind UnknownSiteName { get; } = new(310, "a request named an unknown site", Weight.Warning);
    public static EventKind NotSignedIn { get; } = new(400, "a visitor was not signed in", Weight.Notice);
    public static EventKind NotAllowed { get; } = new(401, "a signed-in person was not allowed", Weight.Warning);
    public static EventKind NoSuchAddress { get; } = new(402, "the address does not exist", Weight.Info);
    public static EventKind WrongData { get; } = new(500, "the data was wrong", Weight.Notice);
    public static EventKind LimitReached { get; } = new(600, "a limit was reached", Weight.Warning);
    public static EventKind OtherWebsite { get; } = new(700, "a request may come from another website", Weight.Warning);
    public static EventKind CopyRefused { get; } = new(800, "a foreign program tried the private connection", Weight.Alarm);
    public static EventKind CopyEnded { get; } = new(801, "a copy of the program ended", Weight.Warning);
    public static EventKind ProgramFailed { get; } = new(900, "the program failed while it answered", Weight.Alarm);
    public static EventKind LogNotWritten { get; } = new(901, "the security log cannot be written", Weight.Alarm);

    public static EventKind LogInterrupted { get; } = new(902, "an incomplete security log line was kept", Weight.Alarm);
    public static EventKind LogResumed { get; } = new(903, "the security log can be written again", Weight.Alarm);

    public static EventKind LogContinues { get; } = new(904, "the security log continues in a new file", Weight.Info);
    public static EventKind LogDeleted { get; } = new(905, "old security log files were deleted", Weight.Notice);
    public static EventKind LogNotDeleted { get; } = new(906, "old security log files could not be deleted", Weight.Warning);
    public static EventKind LogNearlyFull { get; } = new(907, "the space of the security log is nearly used up", Weight.Alarm);

    public static EventKind LogFileMissing { get; } = new(908, "the newest security log file was missing or empty at the start", Weight.Alarm);
    public static EventKind QuestionAsked { get; } = new(1000, "somebody asked the log about people", Weight.Notice);

    public static IReadOnlyList<EventKind> All { get; } =
    [
        Started, StartRefused, Stopped, Answered, VisitorLeft, RequestNotClear, UnknownSiteName, NotSignedIn, NotAllowed,
        NoSuchAddress, WrongData, LimitReached, OtherWebsite, CopyRefused, CopyEnded, ProgramFailed, LogNotWritten, LogInterrupted, LogResumed,
        LogContinues, LogDeleted, LogNotDeleted, LogNearlyFull, LogFileMissing, QuestionAsked,
    ];
}
