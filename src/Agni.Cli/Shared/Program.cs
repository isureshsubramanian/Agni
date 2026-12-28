using System.Runtime.InteropServices;
using Agni.Runtime;

namespace Agni.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        ProgramOutput.UseUtf8();
        TextWriter output = Console.Out;
        (CommandLineInput? input, _) = CommandLineInput.Parse(args);
        bool mcp = input is { Kind: RequestKind.Command, Command.Name: McpServer.Name, Operands.Count: 0 };
        if (mcp)
        {
            Console.SetOut(Console.Error);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Exception exception = e.ExceptionObject as Exception ?? new InvalidOperationException("an unknown failure");
            int code = InternalError
                .ReportAsync(exception, args, null, !mcp && CommandLineInput.AsksForJson(args), Console.Out, Console.Error)
                .GetAwaiter()
                .GetResult();
            Environment.Exit(code);
        };
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        async void End(PosixSignalContext context)
        {
            context.Cancel = true;
            cancellation.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Environment.Exit(128 + (context.Signal == PosixSignal.SIGHUP ? 1 : 15));
        }

        bool listens = !mcp && !OperatingSystem.IsWindows();
        using PosixSignalRegistration? onTerminate = listens ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, End) : null;
        using PosixSignalRegistration? onHangUp = listens ? PosixSignalRegistration.Create(PosixSignal.SIGHUP, End) : null;
        int code = await AgniCommandLine.RunAsync(args, output, Console.Error, cancellation.Token).ConfigureAwait(false);
        await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        await Console.Error.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        return code;
    }
}
