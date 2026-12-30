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

    public static async Task<int> GuardAsync(IEventLog log, Func<Task<int>> run)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(run);
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception problem)
        {
            log.Write(new Happening(Events.Crashed) { Detail = Of(problem) });
            throw;
        }
    }

    public static void TellLastRun(LastRun? run, LiveFolder live, IEventLog log)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(log);
        LiveState? state = live.ReadState();
        bool suddenly = run is { IsKnown: true } ? run.EndedSuddenly : run?.LastSign is not null && state is { Stopped: false };
        if (suddenly && run?.LastSign is { } last)
        {
            last = state is not null && state.Time > last && state.Time <= DateTimeOffset.UtcNow ? state.Time : last;
            log.Write(new Happening(Events.EndedWithoutStop)
            {
                Detail = string.Create(CultureInfo.InvariantCulture, $"its last sign of life was at {last.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss}Z, nobody had asked it to stop"),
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
