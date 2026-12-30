namespace AgniWatch;

public enum Weight
{
    Info,
    Notice,
    Warning,
    Alarm,
}

public sealed record EventKind(int Number, string Meaning, Weight Weight);

internal enum ReleaseOutcome { Excluded, Answered, Failed }

public static class Events
{
    internal static ReleaseOutcome ForRelease(int code, long status) => (code, status) switch
    {
        (200, >= 200 and < 500) => ReleaseOutcome.Answered,
        (200 or 801 or 900, >= 500 and <= 599) => ReleaseOutcome.Failed,
        _ => ReleaseOutcome.Excluded,
    };

    internal const string ConfirmedOwnVisit = "the website answered its own check";

    public static EventKind Started { get; } = new(100, "the program started", Weight.Info);
    public static EventKind StartRefused { get; } = new(101, "the start was refused", Weight.Alarm);
    public static EventKind Stopped { get; } = new(102, "the program stopped", Weight.Info);
    public static EventKind EndedWithoutStop { get; } = new(103, "the last run ended without a proper stop", Weight.Warning);
    public static EventKind AskedToStop { get; } = new(104, "the website was asked to stop", Weight.Info);
    public static EventKind Crashed { get; } = new(105, "the website crashed", Weight.Alarm);
    public static EventKind Answered { get; } = new(200, "a request was answered", Weight.Info);
    public static EventKind VisitorLeft { get; } = new(201, "the visitor left before the answer", Weight.Notice);
    public static EventKind RequestNotClear { get; } = new(300, "a request was not clear and was refused", Weight.Warning);
    public static EventKind UnknownSiteName { get; } = new(310, "a request named an unknown site", Weight.Warning);
    public static EventKind NotSignedIn { get; } = new(400, "a visitor was not signed in", Weight.Notice);
    public static EventKind NotAllowed { get; } = new(401, "a signed-in person was not allowed", Weight.Warning);
    public static EventKind NoSuchAddress { get; } = new(402, "the address does not exist", Weight.Info);
    public static EventKind TrapUsed { get; } = new(410, "a trap key was used", Weight.Alarm);
    public static EventKind WrongData { get; } = new(500, "the data was wrong", Weight.Notice);
    public static EventKind LimitReached { get; } = new(600, "a limit was reached", Weight.Warning);
    public static EventKind TooSlow { get; } = new(610, "the answers are slower than planned", Weight.Warning);
    public static EventKind FastAgain { get; } = new(611, "the answers are as fast as planned again", Weight.Info);
    public static EventKind NotHealthy { get; } = new(620, "the website does not answer its own visit", Weight.Alarm);
    public static EventKind HealthyAgain { get; } = new(621, "the website answers its own visit again", Weight.Info);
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
    public static EventKind DotnetSafe { get; } = new(1020, "the .NET version has no known security problems", Weight.Info);
    public static EventKind DotnetUpdateNeeded { get; } = new(1021, "the .NET version has known security problems", Weight.Alarm);
    public static EventKind DotnetNotKnown { get; } = new(1022, "whether the .NET version has security problems is not known", Weight.Notice);

    public static EventKind AlarmOpened { get; } = new(1010, "an alarm began", Weight.Alarm);
    public static EventKind AlarmWorse { get; } = new(1011, "an alarm became worse", Weight.Alarm);
    public static EventKind AlarmEnded { get; } = new(1012, "an alarm ended", Weight.Alarm);
    public static EventKind AlarmCounted { get; } = new(1013, "an alarm count changed", Weight.Alarm);

    public static EventKind SwitchChanged { get; } = new(1100, "an emergency switch changed", Weight.Notice);
    public static EventKind SwitchFileUnsafe { get; } = new(1101, "the emergency switch file was unsafe and changes were paused", Weight.Alarm);
    public static EventKind SwitchReadOnlyRefused { get; } = new(1102, "a change was refused while the website was read-only", Weight.Notice);
    public static EventKind SwitchPersonRefused { get; } = new(1103, "a blocked person was refused", Weight.Warning);
    public static EventKind SwitchNetworkRefused { get; } = new(1104, "a blocked network was refused", Weight.Warning);
    public static EventKind SwitchKeysRefused { get; } = new(1105, "a request that needed sign-in was refused while keys were off", Weight.Notice);
    public static EventKind SwitchFileRestored { get; } = new(1106, "the emergency switch file could be read again", Weight.Notice);
    public static EventKind AttackStarted { get; } = new(1200, "the owner started a website security self-test", Weight.Notice);
    public static EventKind CertificateRenewal { get; } = new(1300, "the HTTPS certificate expires within 14 days or has expired", Weight.Alarm);
    public static EventKind CertificateRefused { get; } = new(1301, "the website refused the replacement HTTPS certificate", Weight.Alarm);
    public static EventKind CertificateUsable { get; } = new(1302, "the website can use the HTTPS certificate", Weight.Info);
    public static EventKind CertificateRenewed { get; } = new(1303, "the website loaded an HTTPS certificate valid for more than 14 days", Weight.Info);

    public static EventKind ChangeApproved { get; } = new(1400, "a person approved a proposed change", Weight.Notice);

    public static IReadOnlyList<EventKind> All { get; } =
    [
        Started, StartRefused, Stopped, EndedWithoutStop, AskedToStop, Crashed, Answered, TooSlow, FastAgain, NotHealthy, HealthyAgain, VisitorLeft, RequestNotClear, UnknownSiteName, NotSignedIn, NotAllowed,
        NoSuchAddress, TrapUsed, WrongData, LimitReached, OtherWebsite, CopyRefused, CopyEnded, ProgramFailed, LogNotWritten, LogInterrupted, LogResumed,
        LogContinues, LogDeleted, LogNotDeleted, LogNearlyFull, LogFileMissing, QuestionAsked, DotnetSafe, DotnetUpdateNeeded, DotnetNotKnown,
        AlarmOpened, AlarmWorse, AlarmEnded, AlarmCounted,
        SwitchChanged, SwitchFileUnsafe, SwitchReadOnlyRefused, SwitchPersonRefused, SwitchNetworkRefused, SwitchKeysRefused, SwitchFileRestored, AttackStarted,
        CertificateRenewal, CertificateRefused, CertificateUsable, CertificateRenewed, ChangeApproved,
    ];
}
