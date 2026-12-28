using System.Runtime.InteropServices;

namespace AgniWeb.Tool;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["attack"] or ["attack", "--key-file", _])
        {
            return await Attack.RunAsync(Environment.CurrentDirectory, args.Length == 3 ? args[2] : null,
                Console.In, Console.Out, CancellationToken.None).ConfigureAwait(false);
        }

        if (args is ["--version"])
        {
            await Console.Out.WriteLineAsync(LibraryVersion.Text).ConfigureAwait(false);
            return 0;
        }

        if (args is ["--help"])
        {
            await Console.Out.WriteLineAsync(TrapCommand.Usage).ConfigureAwait(false);
            return 0;
        }

        if (args is ["trap", ..])
        {
            return await TrapCommand.RunAsync(args, Environment.CurrentDirectory, Console.Out, Console.Error, TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
        }

        if (args is ["switch", ..])
        {
            return await SwitchCommand.RunAsync(args[1..], Directory.GetCurrentDirectory(), Console.Out, Console.Error, !Console.IsOutputRedirected, CancellationToken.None).ConfigureAwait(false);
        }

        if (args is not ["build", { } file] || !file.EndsWith(".agni", StringComparison.OrdinalIgnoreCase))
        {
            await Console.Error.WriteLineAsync(TrapCommand.Usage).ConfigureAwait(false);
            return 2;
        }

        if (!File.Exists(file))
        {
            await Console.Error.WriteLineAsync($"Not built: the file {file} does not exist.").ConfigureAwait(false);
            return 2;
        }

        using CancellationTokenSource stop = new();
        void End(PosixSignalContext context)
        {
            context.Cancel = true;
            stop.Cancel();
        }

        using PosixSignalRegistration interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, End);
        using PosixSignalRegistration terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, End);
        using PosixSignalRegistration hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, End);
        return await BuildAsync(Path.GetFullPath(file), stop.Token).ConfigureAwait(false);
    }

    private static async Task<int> BuildAsync(string source, CancellationToken cancellationToken)
    {
        try
        {
            PrivateFolder temporary = new();
            await using (temporary.ConfigureAwait(false))
            {
                return await Website.BuildAsync(source, temporary.Place, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Stopped. The folder bin was left whole.", CancellationToken.None).ConfigureAwait(false);
            return 130;
        }
        catch (Exception problem) when (problem is NotBuiltException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"Not built: {problem.Message}", CancellationToken.None).ConfigureAwait(false);
            return 1;
        }
    }
}
