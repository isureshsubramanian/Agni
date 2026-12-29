using System.Globalization;
using AgniWatch.Reader;

namespace AgniWatch.Alarms;

internal sealed record Alarm(int Key, DateTimeOffset Since, DateTimeOffset Last, long Count, long Told, DateTimeOffset? Ended, string Mark)
{
    public const int Down = -1, Hung = -2, Damaged = -3, Quiet = -4, Keys = -5, Addresses = -6,
        Unclear = -7, Version = -8, Screen = -9, File = -10, Unknown = -11, Live = -12, Dotnet = -13, Limits = -14, Denied = -15, Foreign = -16, Copies = -17, Clock = -18;
    public const long MaxCount = 1_000_000_000_000;
    public static readonly int[] SurgeKeys = [Keys, Addresses, Unclear, Limits, Denied, Foreign, Copies];

    public double Baseline { get; init; }
    public long Trigger { get; init; }
    public TimeSpan Covered { get; init; }
    public DateTimeOffset? LowSince { get; init; }
    public string Note { get; init; } = "";
    public string ClosedBy { get; init; } = "";
    public string Reason { get; init; } = "";

    public static long Add(long first, long second) => Math.Min(MaxCount, first + second);

    public bool Open => Ended is null;

    public static bool Certificate(int key) => key == Events.CertificateRenewal.Number || key == Events.CertificateRefused.Number;

    public Alarm NotAfter(DateTimeOffset now) => Certificate(Key) ? this : this with
    {
        Since = ComputerClock.NotAfter(Since, now), Last = ComputerClock.NotAfter(Last, now),
        Ended = Ended is { } end ? ComputerClock.NotAfter(end, now) : null,
        LowSince = LowSince is { } low ? ComputerClock.NotAfter(low, now) : null,
    };

    public static bool Combined(int key) => key is Addresses or Unclear;

    public static string OpeningCounts(int key, long total, long secondary, bool past = false)
    {
        if (!Combined(key) || total >= MaxCount)
        {
            return past ? "past" : "";
        }

        return (past ? "past/" : "") + secondary.ToString(CultureInfo.InvariantCulture);
    }

    public static bool IsKey(int key) => key is >= Clock and <= Down || IsEventKey(key);

    public static bool IsEventKey(int key) => key is > 0 and <= 9999 and not (>= 1010 and <= 1019);

    public static bool IsSiteAlarm(EventKind kind) => kind.Weight == Weight.Alarm && IsEventKey(kind.Number);

    public string Text(TimeZoneInfo zone)
    {
        (string what, string bad, string next) = Key switch
        {
            Down => ("The watcher cannot confirm that the website is running.", Note switch
            {
                "stopped" => $"A website stop was recorded at {ShowTime(Last, zone)}.",
                "crash" => $"A crash was recorded at {ShowTime(Last, zone)}.",
                _ => "",
            }, "Check the website and compare its latest start, stop and live report."),
            Hung => ("No recent sign of progress.", "The website or its reporting may have stopped.", "Check both the website and its live report."),
            Damaged => ($"The security log is damaged or cannot be read. {Note}", "Some events may be missing.", "Run agniwatch check, and keep all log files. They may be needed as evidence. " + CloseWith("log")),
            Quiet => ("The website reports replies that did not appear in the security log.", "Some requests may have gone unrecorded.", "Check the log and its disk space. " + CloseWith("answers")),
            Keys => ("Many requests were refused for missing or wrong keys.", "Someone may be guessing keys.", "Run agniwatch refused and check where the requests came from."),
            Addresses => ("Many requests used unknown addresses or unknown site names.", "", "Check recent changes to site names and links."),
            Unclear => ("Many unclear requests or submissions with invalid data were refused.", "", "Check recent changes to forms and how requests are sent."),
            Limits => ("Many requests were refused because limits were reached.", "Visitors may have to try again.", "Run agniwatch refused and check the limits."),
            Denied => ("Many signed-in requests were refused because they were not allowed.", "Someone may be trying to access restricted pages.", "Run agniwatch refused and check the access rules."),
            Foreign => ("Many requests may come from another website.", "Another site may be sending unwanted requests.", "Run agniwatch refused and check where the requests came from."),
            Copies => ("Many copies of the program ended.", "Requests may be failing.", "Check the website and its copies."),
            Clock => ("Record times disagree with the computer clock.", "The correct time is unknown.", "Check the clock and the order of events."),
            Version => ("Many more requests fail with the new version.", "The share of failed requests has risen sharply.", "Run agniwatch compare and check whether to go back to the previous version."),
            Screen => ("The watcher could not show an alarm on the screen.", "You may have missed a warning.", "Check the screen output and run agniwatch alarms."),
            File => ("The watcher could not save its alarms.", "", "Check disk space and access to the log and alarms folders."),
            Unknown => ("The website wrote an alarm this watcher does not know.", "The website needs attention.", "Use the agniwatch that belongs to this version of the website."),
            Live => ("The watcher could not read the website's live file.", "The website's condition is unknown.", "Check the live folder and its access."),
            Dotnet => ("The .NET inside the website was reported to need an update.", "", "Run agniwatch dotnet to check the running version."),
            _ => WordsOf(Key),
        };
        if (Ended is { } grouped && AlarmRules.Of(Key).RepeatWindow is { } window)
        {
            string period = window == AlarmRules.ShortMemory ? "30 minutes" : "7 days";
            string evidence = Note == "group" ? $"No repeat observed in {period} of verified records."
                : "The earlier watcher did not record a verified period.";
            string count = Count == 1 ? "1 time" : FormattableString.Invariant($"{Count} times");
            return $"Repeat group ended at {ShowTime(grouped, zone)}. {what} Seen {count}. Last seen at {ShowTime(Last, zone)}. {evidence} The cause remains unconfirmed.";
        }

        bool past = Note == "past" || Note.StartsWith("past/", StringComparison.Ordinal);
        if (Combined(Key))
        {
            ReadOnlySpan<char> split = past && Note.Length > 4 ? Note.AsSpan(5) : Note.AsSpan();
            string counts = !long.TryParse(split, NumberStyles.None, CultureInfo.InvariantCulture, out long second) || second > Trigger || Trigger == 0
                ? "Separate opening counts are unavailable."
                : Key == Addresses
                ? FormattableString.Invariant($"The opening five minutes included {Trigger - second} unknown addresses and {second} unknown site names.")
                : FormattableString.Invariant($"The opening five minutes included {Trigger - second} unreadable requests and {second} submissions with invalid data.");
            what += " " + counts;
        }

        if (past && Ended is { } end)
        {
            return $"{what} This happened while nobody was watching, from {ShowTime(Since, zone)} to {ShowTime(end, zone)}. {next}";
        }

        string began = ShowTime(Since, zone);
        string when = Open ? $"Open since {began}" : $"Over since {ShowTime(Ended.GetValueOrDefault(), zone)} (began {began})";
        if (ClosedBy.Length > 0 && Ended is { } closed)
        {
            return $"Closed at {ShowTime(closed, zone)} by {LogText.Show(ClosedBy)} (began {began}). {what} Reason: {LogText.Show(Reason)}";
        }

        bool state = Key is Down or Hung or Damaged or Quiet or Screen or File or Live or Dotnet or Clock;
        string total = state ? "" : Count == 1 ? ", 1 time" : FormattableString.Invariant($", {Count} times");
        if (Key == File)
        {
            string evidence = (Open, Note) switch
            {
                (true, "partial") => "Recent decisions were saved. Earlier alarm history is incomplete. Keep the earlier files and check the saved alarms.",
                (true, "pending") => "The watcher could not save its alarms. Earlier alarm history is incomplete.",
                (true, "damaged") => "The alarm file was damaged or could not be read. The watcher could not save its alarms. Preserve the files and check access.",
                (true, _) => what + " " + next,
                (false, "read") => "The alarm file was damaged or unreadable. The watcher could not save its alarms then. Earlier records are readable again and pending decisions were saved.",
                (false, "saved") => what + " Pending decisions were saved.",
                _ => "The older record does not say how much alarm history was recovered.",
            };
            return $"{when}. {evidence}";
        }

        if (Key == Dotnet)
        {
            string[] checks = Note.Split('|', 2);
            string first = checks[0].Length == 0 ? "The earlier result has no version or check time."
                : $"Update advised for {LogText.Show(checks[0])}.";
            string later = Open ? $"A later successful check is still needed. {next}"
                : checks.Length == 2 ? $"A later check found no update needed for {LogText.Show(checks[1])}."
                : "The earlier watcher did not record the later assessment.";
            return $"{when}. {what} {first} {later}";
        }

        if (!Open && Combined(Key))
        {
            string evidence = LowSince is null || Note.Length == 0 ? "The record does not confirm a full low period."
                : "The combined count stayed low for five minutes. The cause remains unconfirmed.";
            return $"{when}{total}. {what} {evidence}";
        }

        if (!Open && Key == Version)
        {
            string evidence = Note.EndsWith("/replacement", StringComparison.Ordinal)
                ? "A different version has a lower failure rate than the warning threshold. The earlier version may still have a problem."
                : Note.EndsWith("/same", StringComparison.Ordinal)
                ? "The last 200 comparable requests on that version were below the warning threshold."
                : "The older watcher did not record which version provided the later evidence.";
            return $"{when}. Earlier warning — {what} {evidence}";
        }

        if (!Open && Key is Down or Hung)
        {
            string reason = Note switch
            {
                "activity" => "The watcher observed new website activity.",
                "stopped" when Key == Hung => "The website stopped. Check the separate availability warning.",
                _ => "The older watcher did not record the evidence for this ending.",
            };
            return $"{when}. Earlier warning — {what} {reason}";
        }

        if (Key == Events.LogNotWritten.Number)
        {
            if (Open)
            {
                return $"{when}{total}. {what} We cannot confirm that recording has resumed. {next}";
            }

            if (Note.Length == 0)
            {
                return $"{when}{total}. {what} The older watcher did not record how it verified recovery.";
            }

            string loss = long.TryParse(Note, CultureInfo.InvariantCulture, out long lost) && lost > 0
                ? FormattableString.Invariant($" The writer reported {lost} lost events.") : "";
            return $"{when}{total}. Earlier warning — {what} Recording resumed.{loss}";
        }

        string ending = Key == Clock ? Note == "observed"
            ? "After 30 minutes of observation, new records agree with the clock. The correct time is still unknown."
            : "The earlier watcher did not record how it checked the times."
            : "The problem cleared. Run agniwatch alarms to check for other open alarms.";
        return Open ? $"{when}{total}. {what} {(bad.Length > 0 ? bad + " " : "")}{next}"
            : $"{when}{total}. {what} {ending}";
    }

    private static string CloseWith(string word) => $"When you have looked into it, close this alarm with agniwatch alarms close {word} --why \"your reason\".";

    private static string ShowTime(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static (string, string, string) WordsOf(int key)
    {
        if (Events.All.FirstOrDefault(one => one.Number == key) is not { } kind)
        {
            return (FormattableString.Invariant($"The website wrote alarm WEB-{key:0000}."),
                "The website needs attention.", "Use the agniwatch that belongs to this version of the website.");
        }

        string what = char.ToUpperInvariant(kind.Meaning[0]) + kind.Meaning[1..] + ".";
        string next = key switch
        {
            101 => "Check the website settings and start it again.",
            105 => "Check the website and restart it.",
            620 => "Run agniwatch now and restart the website if it stays unhealthy.",
            900 => "Tell the website developer when failures began.",
            _ => Explain.Of(kind).Do,
        };
        return (what, "The website needs attention.", next);
    }
}
