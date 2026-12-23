using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Agni.Cli;

internal static class ProgramRunner
{
    public static Task<int> RunAsync(
        string dotnet,
        string programPath,
        IReadOnlyList<string> arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken) =>
        RunAsync(dotnet, programPath, arguments, new Dictionary<string, string>(StringComparer.Ordinal), output, error, cancellationToken);

    public static Task<int> RunAsync(
        string dotnet,
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken) =>
        RunAsync(dotnet, programPath, arguments, environment, output, error, false, cancellationToken);

    public static async Task<int> RunAsync(
        string dotnet,
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        TextWriter output,
        TextWriter error,
        bool closeInput,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = closeInput,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add(programPath);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (KeyValuePair<string, string> variable in environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }

        using var process = new Process { StartInfo = start };
        process.Start();
        if (closeInput)
        {
            process.StandardInput.Close();
        }

        void StopOnExit(object? sender, EventArgs e) => Stop(process);
        AppDomain.CurrentDomain.ProcessExit += StopOnExit;
        using PosixSignalRegistration onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => Stop(process));
        using PosixSignalRegistration onHangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => Stop(process));
        try
        {
            Task pumpOutput = PumpAsync(process.StandardOutput, output, CancellationToken.None);
            Task pumpError = PumpAsync(process.StandardError, error, CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Stop(process);
                await Task.WhenAll(pumpOutput, pumpError).ConfigureAwait(false);
                throw;
            }

            await Task.WhenAll(pumpOutput, pumpError).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= StopOnExit;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }
    }

    private static async Task PumpAsync(StreamReader reader, TextWriter writer, CancellationToken cancellationToken)
    {
        char[] buffer = new char[4096];
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return;
            }

            await writer.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
