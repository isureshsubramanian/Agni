using AgniWatch.Alarms;
using AgniWatch.Reader;

namespace AgniWatch.Tool;

internal static class AlarmCommand
{
    public static async Task<int> RunAsync(Question question, string version, TextWriter output, TextWriter errors, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (question.AlarmCommand == "watch")
        {
            Screen screen = new(output);
            await screen.TellAsync("Watching the website for problems. Press Ctrl+C to stop watching.", cancellationToken).ConfigureAwait(false);
            await using AlarmWatch watch = new(question.Folder, version, screen, time);
            await watch.RunAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        (IReadOnlyList<string> alarms, bool damaged) = await Task.Run(
            () => AlarmWatch.Read(question.Folder, time, question.Json, cancellationToken), cancellationToken).ConfigureAwait(false);
        string title = damaged ? "Some saved alarms could not be read. Run agniwatch alarms again. If it still fails, check the alarms folder and keep the log."
            : alarms.Count == 0 ? "No saved alarms. Run agniwatch watch to look for problems."
            : "The newest alarms, open ones first. Follow the advice for open alarms.";
        if (question.Json)
        {
            LogAnswer answer = new(title, alarms.Count > 0, [], alarms) { Damage = damaged ? [title] : [] };
            await output.WriteAsync(answer.ToJson().AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await (damaged ? errors : output).WriteLineAsync(title.AsMemory(), cancellationToken).ConfigureAwait(false);
            foreach (string alarm in alarms)
            {
                await output.WriteLineAsync(alarm.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return damaged ? 3 : alarms.Count == 0 ? 1 : 0;
    }

    private sealed class Screen(TextWriter output) : IAlarmWay
    {
        public async ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken)
        {
            try
            {
                await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                return false;
            }
        }
    }
}
