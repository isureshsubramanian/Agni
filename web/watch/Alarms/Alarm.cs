using System.Globalization;
using AgniWatch.Reader;

namespace AgniWatch.Alarms;

internal sealed record Alarm(int Key, DateTimeOffset Since, DateTimeOffset Last, long Count, long Told, DateTimeOffset? Ended, string Mark)
{
    public const int Down = -1, Hung = -2, Damaged = -3, Quiet = -4, Keys = -5, Addresses = -6,
        Unclear = -7, Version = -8, Screen = -9, File = -10, Unknown = -11, Live = -12, Dotnet = -13;

    public bool Open => Ended is null;

    public static bool IsKey(int key) => key is >= Dotnet and <= Down || IsEventKey(key);

    public static bool IsEventKey(int key) => key is > 0 and <= 9999 and not (>= 1010 and <= 1019);

    public static bool IsSiteAlarm(EventKind kind) => kind.Weight == Weight.Alarm && IsEventKey(kind.Number);

    public string Text(TimeZoneInfo zone)
    {
        (string what, string bad, string next) = Key switch
        {
            Down => ("The website is not running.", "Visitors cannot use it.", "Start the website."),
            Hung => ("The website stopped updating its live file.", "The website may have stopped or become stuck.", "Check whether it is running and restart it if needed."),
            Damaged => ("The security log is damaged or cannot be read.", "Some events may be missing.", "Keep the log and check its access and disk space."),
            Quiet => ("The website reports replies that did not appear in the security log.", "Some requests may have gone unrecorded.", "Check the log and its disk space."),
            Keys => ("Many requests were refused for missing or wrong keys.", "Someone may be guessing keys.", "Run agniwatch refused and check where the requests came from."),
            Addresses => ("Many requests asked for unknown addresses.", "Someone may be looking for a way in.", "Run agniwatch refused and check where the requests came from."),
            Unclear => ("Many unclear requests were refused.", "A program may be sending bad requests.", "Run agniwatch refused and check where the requests came from."),
            Version => ("Many more requests fail with the new version.", "The share of failed requests has risen sharply.", "Run agniwatch compare and check whether to go back to the previous version."),
            Screen => ("The watcher could not show an alarm on the screen.", "You may have missed a warning.", "Check the screen output and run agniwatch alarms."),
            File => ("The watcher could not save its alarms.", "The alarm history may be incomplete.", "Check disk space and access to the log and alarms folders."),
            Unknown => ("The website wrote an alarm this watcher does not know.", "The website needs attention.", "Use the agniwatch that belongs to this version of the website."),
            Live => ("The watcher could not read the website's live file.", "The website's condition is unknown.", "Check the live folder and its access."),
            Dotnet => ("The .NET inside the website has known security problems.", "Attackers may know them too.", "Run agniwatch dotnet. It says which .NET to install and what to do then."),
            _ => WordsOf(Key),
        };
        string began = ShowTime(Since, zone);
        string when = Open ? $"Open since {began}" : $"Over since {ShowTime(Ended.GetValueOrDefault(), zone)} (began {began})";
        string total = Count == 1 ? "1 time" : FormattableString.Invariant($"{Count} times");
        return Open ? $"{when}, {total}. {what} {bad} {next}"
            : $"{when}, {total}. {what} The problem cleared. Run agniwatch alarms to check for other open alarms.";
    }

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
