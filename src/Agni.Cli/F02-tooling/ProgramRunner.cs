using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Agni.Runtime;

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

    public static Task<int> RunAsync(
        string dotnet,
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        TextWriter output,
        TextWriter error,
        bool closeInput,
        CancellationToken cancellationToken) =>
        RunAsync(dotnet, programPath, arguments, environment, output, error, closeInput, TimeSpan.Zero, cancellationToken);

    public static Task<int> RunLettingEndAsync(
        string dotnet,
        string programPath,
        TextWriter output,
        TextWriter error,
        TimeSpan letEnd,
        CancellationToken cancellationToken) =>
        RunAsync(dotnet, programPath, [], new Dictionary<string, string>(StringComparer.Ordinal), output, error, false, letEnd, cancellationToken);

    private static async Task<int> RunAsync(
        string dotnet,
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        TextWriter output,
        TextWriter error,
        bool closeInput,
        TimeSpan letEnd,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        bool direct = ProgramOutput.IsStandard(output);
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = !direct,
            RedirectStandardError = true,
            RedirectStandardInput = closeInput,
            UseShellExecute = false,
            CreateNoWindow = letEnd == TimeSpan.Zero || !OperatingSystem.IsWindows(),
            WorkingDirectory = Environment.CurrentDirectory,
            StandardOutputEncoding = direct ? null : new UTF8Encoding(false),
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

        string hook = typeof(Agni.Runtime.AgniText).Assembly.Location;
        start.Environment.TryGetValue("DOTNET_STARTUP_HOOKS", out string? hooks);
        start.Environment["DOTNET_STARTUP_HOOKS"] = hooks is null ? hook : hook + Path.PathSeparator + hooks;

        using Process command = Process.GetCurrentProcess();
        long started = command.StartTime.ToUniversalTime().Ticks;
        start.Environment.TryGetValue("AGNI_COMMAND_PROCESS", out string? original);
        string identity = FormattableString.Invariant($"{command.Id}:{started}");
        start.Environment["AGNI_COMMAND_PROCESS"] = original is null ? identity : identity + ":" + original;

        using var process = new Process { StartInfo = start };
        process.Start();
        if (closeInput)
        {
            process.StandardInput.Close();
        }

        void StopOnExit(object? sender, EventArgs e) => Stop(process);
        AppDomain.CurrentDomain.ProcessExit += StopOnExit;
        using var asked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void Terminate(PosixSignalContext context)
        {
            if (letEnd == TimeSpan.Zero)
            {
                Stop(process);
                return;
            }

            context.Cancel = true;
            asked.Cancel();
        }

        using PosixSignalRegistration? onTerminate = OperatingSystem.IsWindows() ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGTERM, Terminate);
        using PosixSignalRegistration? onHangUp = OperatingSystem.IsWindows() ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => Stop(process));
        try
        {
            Task pumpOutput = direct ? Task.CompletedTask : PumpAsync(process.StandardOutput, output, CancellationToken.None);
            Task pumpError = PumpAsync(process.StandardError, error, CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(asked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (letEnd > TimeSpan.Zero && await EndedAsync(process, letEnd).ConfigureAwait(false))
                {
                    await Task.WhenAll(pumpOutput, pumpError).ConfigureAwait(false);
                    return process.ExitCode;
                }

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

    private static async Task<bool> EndedAsync(Process process, TimeSpan letEnd)
    {
        if (!OperatingSystem.IsWindows())
        {
            AskToEnd(process);
        }

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(letEnd).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static void AskToEnd(Process process)
    {
        try
        {
            using Process? signal = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-s", "TERM", process.Id.ToString(CultureInfo.InvariantCulture) }, UseShellExecute = false });
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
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
        int held = 0;
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(held), cancellationToken).ConfigureAwait(false);
            int total = held + count;
            held = count > 0 && char.IsHighSurrogate(buffer[total - 1]) ? 1 : 0;
            await writer.WriteAsync(buffer.AsMemory(0, total - held), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return;
            }

            buffer[0] = buffer[total - 1];
        }
    }
}
