using AgniWatch;
using AgniWatch.Alarms;
using AgniWatch.Dotnet;
using AgniWatch.Live;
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
            await using AlarmWatch watch = new(question.Folder, version, screen, time)
            {
                CheckRuntime = stop => CheckRuntimeAsync(question.Folder, time, stop),
            };
            await watch.RunAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        LogFile.CheckReadable(question.Folder);
        if (question.Close is { } close)
        {
            CloseReply reply = await AlarmWatch.CloseAsync(question.Folder, version, close, time, cancellationToken).ConfigureAwait(false);
            await (reply.Done ? output : errors).WriteLineAsync(reply.Text.AsMemory(), cancellationToken).ConfigureAwait(false);
            return reply.Done ? 0 : 1;
        }

        (IReadOnlyList<string> alarms, bool damaged) = await Task.Run(
            () => AlarmWatch.Read(question.Folder, time, question.Json, cancellationToken), cancellationToken).ConfigureAwait(false);
        const string broken = "Some saved alarms could not be read. Run agniwatch alarms again. If it still fails, check the alarms folder and keep the log.";
        LogAnswer answer = new(damaged ? "The list of saved alarms may be incomplete." : alarms.Count == 0 ? "No saved alarms. Run agniwatch watch to look for problems."
            : "The newest alarms, open ones first. Follow the advice for open alarms.", alarms.Count > 0, [], alarms)
        { NotKnown = broken, Damage = damaged ? [broken] : [] };
        if (question.Json)
        {
            await output.WriteAsync(answer.ToJson().AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await (damaged ? errors : output).WriteLineAsync(answer.Headline.AsMemory(), cancellationToken).ConfigureAwait(false);
            foreach (string alarm in alarms)
            {
                await output.WriteLineAsync(alarm.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return damaged ? 3 : alarms.Count == 0 ? 1 : 0;
    }

    private static async Task<RuntimeCheck?> CheckRuntimeAsync(string folder, TimeProvider time, CancellationToken cancellationToken)
    {
        LiveState? state = await Task.Run(() => new LiveFolder(folder).ReadState(), cancellationToken).ConfigureAwait(false);
        if (state is not { Stopped: false } || !DotnetList.TryParseVersion(state.Dotnet, out _, out string version))
        {
            return null;
        }

        DotnetCheckResult result = await new DotnetCheck(folder, time).CheckDailyAsync(version, cancellationToken).ConfigureAwait(false);
        return new RuntimeCheck(state.Started, result);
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
