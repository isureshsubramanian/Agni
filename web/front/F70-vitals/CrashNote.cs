using System.Globalization;
using AgniWatch;
using AgniWatch.Live;

namespace AgniWeb.Front;

internal static class CrashNote
{
    public static void Watch(IEventLog log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, happened) =>
        {
            if (happened.ExceptionObject is Exception problem)
            {
                log.Write(new Happening(Events.Crashed) { Detail = Of(problem) });
            }
        };
    }

    public static string Of(Exception problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        string line = problem.StackTrace?.Split('\n')[0].Trim() ?? "";
        int end = line.IndexOf('(', StringComparison.Ordinal);
        return $"{problem.GetType().Name} {(end > 0 ? line[..end] : "at an unknown place")}";
    }

    public static void TellLastRun(LiveFolder live, IEventLog log)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(log);
        if (live.ReadState() is { Stopped: false } last)
        {
            log.Write(new Happening(Events.EndedWithoutStop)
            {
                Detail = string.Create(CultureInfo.InvariantCulture, $"its last sign of life was at {last.Time.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss}Z, nobody had asked it to stop"),
            });
        }
    }

    public static string WordsFor(int exitCode) => exitCode switch
    {
        134 or 6 or -1073740791 => "it crashed",
        137 or 9 => "it was killed, perhaps because the memory was short",
        139 or 11 or -1073741819 => "it crashed on a memory fault",
        -532462766 => "an error was not handled",
        _ => "it ended by itself",
    };
}
