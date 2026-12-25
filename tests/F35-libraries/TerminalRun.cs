using System.Diagnostics;
using System.Text;
using Agni.TestRunner;
using Agni.Tests.Tooling;

namespace Agni.Tests.Libraries;

internal static class TerminalRun
{
    private static readonly string[] Prompts = ["Type yes to approve", "Enter the approver's name", "Enter the urgent fix reason", "Type yes to record"];

    public static bool Available => !OperatingSystem.IsWindows() && File.Exists("/usr/bin/script");

    public static async Task<ProcessResult> AgniAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        string[] command = [ProcessRun.DotnetPath(), Tooling.Agni.Program, .. arguments];
        var start = new ProcessStartInfo("/usr/bin/script")
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        string[] terminal = OperatingSystem.IsMacOS()
            ? ["-q", "/dev/null", .. command]
            : ["-qec", string.Join(' ', command.Select(static part => "'" + part.Replace("'", "'\\''", StringComparison.Ordinal) + "'")), "/dev/null"];
        foreach (string argument in terminal)
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string? value) in CliKit.NoModelEnvironment)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The pretend terminal could not be started.");
        try
        {
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            string shown = await AnswerAsync(process, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, shown, shown + await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }

    private static async Task<string> AnswerAsync(Process process, CancellationToken cancellationToken)
    {
        var shown = new StringBuilder();
        while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            shown.Append(line).Append('\n');
            string? prompt = Prompts.FirstOrDefault(text => line.Contains(text, StringComparison.Ordinal));
            if (prompt is null)
            {
                continue;
            }

            string answer = prompt.StartsWith("Type", StringComparison.Ordinal) ? "yes" : "Agni tests";
            await process.StandardInput.WriteAsync((answer + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return shown.ToString();
    }
}
