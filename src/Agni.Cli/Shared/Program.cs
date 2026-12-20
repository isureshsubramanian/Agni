using Agni.Runtime;

namespace Agni.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        ProgramOutput.UseUtf8();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Exception exception = e.ExceptionObject as Exception ?? new InvalidOperationException("an unknown failure");
            int code = InternalError
                .ReportAsync(exception, args, null, CommandLineInput.AsksForJson(args), Console.Out, Console.Error)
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

        int code = await AgniCommandLine.RunAsync(args, Console.Out, Console.Error, cancellation.Token).ConfigureAwait(false);
        await Console.Out.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        await Console.Error.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        return code;
    }
}
