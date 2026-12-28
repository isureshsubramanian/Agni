using System.Runtime.InteropServices;
using AgniWatch.Reader;

namespace AgniWatch.Tool;

internal static class Program
{
    private const string Version = "0.3.0";

    private const string Usage = """
        agniwatch shows how your website is doing and answers questions about its security log.
        It never changes the website or its security log.

          agniwatch watch                         tells you about problems until Ctrl+C
          agniwatch alarms                        shows saved alarms, open ones first
          agniwatch alarms close log --why "..."  closes the alarm about a damaged log, after you looked into it
          agniwatch alarms close answers --why "..."
                                                  the same for answers that are missing in the log

          agniwatch live                          how it is doing, again every 2 seconds, until Ctrl+C
          agniwatch now                           the same, once
          agniwatch slow                          the newest slow and failed requests
          agniwatch parts                         which part of the website takes how much time
          agniwatch addresses                     who may use each address and what data it uses
          agniwatch addresses --since <file>      what changed since an older address list
          agniwatch dotnet                        does this .NET have known security problems

          agniwatch number 7KGJ-Z6PG              what happened to one request
          agniwatch person 1                      what one person did, in order (last 7 days)
          agniwatch refused                       what was refused most, and why (last 7 days)
          agniwatch compare                       what is different since the last version
          agniwatch compare 1.4.1 1.4.2           the same for two versions
          agniwatch check                         is the log whole
          agniwatch incident "2026-12-28 14:00" "2026-12-28 15:30"
                                                  report about a time, also what is not known
          agniwatch month 2026-12                 one plain page about a month

        Also possible:
          --log <folder>   the log folder; without it, the one in web.settings, usually logs
          --days 30        for person and refused
          --json           the answer as data, for programs and AI agents

        Times are the times of this computer; with --json they are world time (Z).
        A month always begins and ends by the clock of this computer.
        Answers that can show people or network addresses are written down first, in logs/questions.
        To see who asked:  agniwatch person <user name of the computer> --log logs/questions

        For scripts: 0 answered, 1 nothing found, 2 not answered, 3 a record is missing, damaged, changed or unsafe to read.
        """;

    private static async Task<int> Main(string[] args)
    {
        using CancellationTokenSource stop = new();
        using PosixSignalRegistration interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, signal =>
        {
            signal.Cancel = true;
            stop.Cancel();
        });
        return await RunAsync(args, Console.Out, Console.Error, TimeProvider.System, stop.Token).ConfigureAwait(false);
    }

    internal static Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors, TimeProvider time, CancellationToken cancellationToken) =>
        RunAsync(args, Environment.CurrentDirectory, output, errors, time, null, cancellationToken);

    internal static async Task<int> RunAsync(string[] args, string start, TextWriter output, TextWriter errors, TimeProvider time,
        Func<Uri, CancellationToken, Task<string>>? fetch, CancellationToken cancellationToken)
    {
        if (args is ["--version"])
        {
            await output.WriteLineAsync(Version.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 0;
        }

        if (args is [] or ["--help"])
        {
            await output.WriteLineAsync(Usage.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 0;
        }

        if (args is ["addresses", ..])
        {
            try
            {
                return await AddressesCommand.RunAsync(args[1..], start, output, errors, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await errors.WriteLineAsync("Stopped. Run agniwatch addresses again to read the list.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
                return 130;
            }
        }

        (Question? question, string problem) = Question.Read(args, start, Environment.UserName, time);
        if (question is null)
        {
            await errors.WriteLineAsync((problem.Length > 0 ? problem : Usage).AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        try
        {
            if (question.Ask is not { } ask)
            {
                return await AlarmCommand.RunAsync(question, Version, output, errors, time, cancellationToken).ConfigureAwait(false);
            }

            LogReader reader = new(question.Folder, Version, time, question.Json) { Fetch = fetch };
            if (question.Live && !question.Json && ReferenceEquals(output, Console.Out) && !Console.IsOutputRedirected)
            {
                await LiveScreen.ShowAsync(reader, cancellationToken).ConfigureAwait(false);
                return 0;
            }

            LogAnswer answer = await ask(reader, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync((question.Json ? answer.ToJson() : answer.ToText()).AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return answer.Damage.Count > 0 ? 3 : answer.Found ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            await errors.WriteLineAsync(("Stopped. Run agniwatch again to start over.").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 130;
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            await errors.WriteLineAsync(($"Not answered: there is no security log in {Path.GetFullPath(question.Folder)}. Go to the folder of your website, or name the log folder with --log.").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await errors.WriteLineAsync(($"Not answered: {failure.Message}").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
    }
}
