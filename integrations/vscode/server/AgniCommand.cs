using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Agni.LanguageServer;

internal static class AgniCommand
{
    private static readonly System.Threading.Lock Gate = new();

    private static readonly HashSet<Process> Running = [];

    private static bool _closed;

    public static async Task<JsonDocument?> RunAsync(string command, string path, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "agni.dll"));
        start.ArgumentList.Add(command);
        start.ArgumentList.Add(Path.GetFileName(path));
        start.ArgumentList.Add("--json");
        using Process process = Start(start, cancellationToken);
        try
        {
            process.StandardInput.Close();
            Task<string> errors = process.StandardError.ReadToEndAsync(cancellationToken);
            string output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return output.TrimStart().StartsWith('{') ? JsonDocument.Parse(output) : null;
        }
        finally
        {
            lock (Gate)
            {
                Running.Remove(process);
                Kill(process);
            }
        }
    }

    public static void StopAll()
    {
        lock (Gate)
        {
            _closed = true;
            foreach (Process process in Running)
            {
                Kill(process);
            }
        }
    }

    private static Process Start(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        lock (Gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed)
            {
                throw new OperationCanceledException("The server is stopping.");
            }

            Process process = Process.Start(start) ?? throw new IOException("The agni command could not be started.");
            Running.Add(process);
            return process;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
        }
    }
}
