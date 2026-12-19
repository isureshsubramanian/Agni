using System.Diagnostics;
using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class CliRunTests
{
    [Test(Smoke = true)]
    private static async Task Run_prints_the_program_output_and_exits_0(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-ok");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        string sample = await File.ReadAllTextAsync(CliKit.SamplePath("cli-hello.agni"), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-hello.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(string.Join("\n", CliKit.ExpectedLines(sample)) + "\n", result.Output, "standard output");
        Check.Equal(string.Empty, result.Error, "standard error");
    }

    [Test(Smoke = true)]
    private static async Task Run_returns_the_number_main_gives_back(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-exit");
        await kit.CopySampleAsync("cli-exit-code.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-exit-code.agni").ConfigureAwait(false);
        Check.Equal(7, result.ExitCode, "exit code");
        Check.Equal("leaving with 7\n", result.Output, "standard output");
    }

    [Test(Smoke = true)]
    private static async Task Run_of_a_stopped_program_gives_70_and_the_exact_stop_message(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-stop");
        await kit.CopySampleAsync("cli-stop.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-stop.agni").ConfigureAwait(false);
        Check.Equal(70, result.ExitCode, "exit code");
        Check.Equal("before\n", result.Output, "standard output");
        Check.Equal("Agni stopped the program: division by zero in 7 / 0 at cli-stop.agni:7:15\n", result.Error, "standard error");
    }

    [Test]
    private static async Task Run_of_a_file_with_errors_exits_1_and_runs_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-errors");
        await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-type-error.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Contains("error AGNI2005", result.Error);
        Check.Contains("cli-type-error.agni: 1 error.", result.Error);
    }

    [Test]
    private static async Task Run_leaves_no_files_beside_the_source(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-clean");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-hello.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.SameItems(["cli-hello.agni"], kit.FileNames(), "files beside the source");
    }

    [Test]
    private static async Task Run_in_json_reports_the_output_and_the_exit_code(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-json");
        await kit.CopySampleAsync("cli-stop.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-stop.agni", "--json").ConfigureAwait(false);
        Check.Equal(70, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("run", root.GetProperty("command").GetString(), "command");
        Check.Equal("ran", root.GetProperty("status").GetString(), "status");
        Check.Equal(70, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.Equal("before\n", root.GetProperty("output").GetString()!.ReplaceLineEndings("\n"), "output");
        Check.Contains("Agni stopped the program: division by zero", root.GetProperty("error").GetString()!);
    }

    [Test]
    private static async Task Ctrl_c_stops_the_run_with_130(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-ctrl-c");
        string source = await kit.CopySampleAsync("cli-forever.agni", cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
        {
            using var stopSoon = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopSoon.CancelAfter(TimeSpan.FromSeconds(5));
            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = await AgniCommandLine.RunAsync(["run", source], output, error, stopSoon.Token).ConfigureAwait(false);
            Check.Equal(130, code, "exit code");
            Check.Contains("Cancelled.", error.ToString());
            return;
        }

        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            WorkingDirectory = kit.Folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Agni.Program);
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("cli-forever.agni");
        using var process = new Process { StartInfo = start };
        process.Start();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            string? first = await process.StandardOutput.ReadLineAsync(limit.Token).ConfigureAwait(false);
            Check.Equal("started", first, "first line");
            ProcessResult signal = await ProcessRun
                .RunAsync("kill", ["-INT", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)], kit.Folder, environment: null, limit.Token)
                .ConfigureAwait(false);
            Check.Equal(0, signal.ExitCode, "kill exit code");
            Task<string> error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            Check.Equal(130, process.ExitCode, "exit code");
            Check.Contains("Cancelled.", await error.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
