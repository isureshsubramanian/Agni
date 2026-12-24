using System.Diagnostics;
using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Tooling;

internal static class CliRunTests
{
    [Test(Smoke = true)]
    private static Task Run_reports_outcomes(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Output and exit code", Run_reports_program_results_and_leaves_no_files),
                ("Diagnostics and stops", Run_reports_diagnostics_and_program_stops),
                ("Forced CLI exit ends the program", Forced_exit_ends_the_program),
                ("A program stops when nobody reads its output", Program_stops_when_its_output_is_closed),
                ("A program runs to its end when its output was never open", Program_runs_without_an_output),
                ("A long output keeps every emoji whole", Long_output_keeps_characters_whole),
                ("A dotnet wrapper can launch a program", Dotnet_wrapper_launches_program),
                ("The program receives the original environment", Program_receives_original_environment),
                ("JSON build failure", Owner171CliTests.D169_run_in_json_of_a_file_with_errors_says_not_built),
                ("Paths in debug files and stops", Owner171CliTests.D171_debug_file_maps_the_path_and_stop_message_keeps_the_typed_path),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Program_stops_when_its_output_is_closed(CancellationToken cancellationToken)
    {
        await StopsWhenClosedAsync("fn main() {\n    while true {\n        print(\"line\")\n    }\n}\n", cancellationToken).ConfigureAwait(false);
        await StopsWhenClosedAsync("foreign \"System.Threading.Thread\" {\n    fn Sleep(milliseconds_timeout: Int)\n}\n\nfn main() {\n    print(\"line\")\n    Sleep(500)\n    print(\"unread\")\n    assert 1 == 2\n}\n", cancellationToken).ConfigureAwait(false);
    }

    private static async Task StopsWhenClosedAsync(string program, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("closed-output");
        string source = await kit.WriteAsync("main.agni", program, cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { Agni.Program, "run", source })
        {
            start.ArgumentList.Add(argument);
        }

        using Process command = Process.Start(start)!;
        try
        {
            Task<string> error = command.StandardError.ReadToEndAsync(cancellationToken);
            Check.Equal("line", await command.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false), "the first line");
            command.StandardOutput.Close();
            Task ended = command.WaitForExitAsync(cancellationToken);
            Check.True(await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken)).ConfigureAwait(false) == ended,
                "The program was still running ten seconds after its output was closed.");
            Check.Equal(141, command.ExitCode, "exit code");
            Check.Equal(string.Empty, await error.ConfigureAwait(false), "no message");
        }
        finally
        {
            if (!command.HasExited)
            {
                command.Kill(entireProcessTree: true);
            }
        }
    }

    private static async Task Program_runs_without_an_output(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using CliKit kit = CliKit.Open("no-output");
        string source = await kit.WriteAsync("main.agni", "fn main() -> Int {\n    for i in 0..60000 {\n        print(\"line {i}\")\n    }\n    return 7\n}\n", cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-c", "exec \"$@\" >&-", "sh", ProcessRun.DotnetPath(), Agni.Program, "run", source })
        {
            start.ArgumentList.Add(argument);
        }

        using Process command = Process.Start(start)!;
        try
        {
            Task<string> error = command.StandardError.ReadToEndAsync(cancellationToken);
            Task ended = command.WaitForExitAsync(cancellationToken);
            Check.True(await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(15), cancellationToken)).ConfigureAwait(false) == ended, "The program was still running after 15 seconds.");
            Check.Equal(7, command.ExitCode, "exit code");
            Check.Equal(string.Empty, await error.ConfigureAwait(false), "no message");
        }
        finally
        {
            if (!command.HasExited)
            {
                command.Kill(entireProcessTree: true);
            }
        }
    }

    private static async Task Long_output_keeps_characters_whole(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("whole-characters");
        string line = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 5000));
        await kit.WriteAsync("main.agni", "fn main() {\n    for i in 0..20 {\n        print(\"" + line + "\")\n    }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error);
        Check.True(result.Output == string.Concat(Enumerable.Repeat(line + "\n", 20)), "every character arrives whole");
    }

    private static async Task Forced_exit_ends_the_program(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("forced-exit");
        string source = await kit.WriteAsync("main.agni", """
            foreign "System.Threading.Thread" {
                fn Sleep(milliseconds_timeout: Int)
            }

            fn main() {
                print("ready")
                Sleep(4000)
            }
            """, cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { Agni.Program, "run", source })
        {
            start.ArgumentList.Add(argument);
        }

        using Process command = Process.Start(start)!;
        try
        {
            string? ready = await command.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            Check.Equal("ready", ready, ready is null ? await command.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false) : "");
            command.Kill();
            Task<string> remaining = command.StandardOutput.ReadToEndAsync(cancellationToken);
            Task finished = await Task.WhenAny(remaining, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken)).ConfigureAwait(false);
            await remaining.ConfigureAwait(false);
            Check.True(finished == remaining, "The program was still running two seconds after the command was killed.");
        }
        finally
        {
            if (!command.HasExited)
            {
                command.Kill(entireProcessTree: true);
            }

            await command.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task Dotnet_wrapper_launches_program(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using CliKit kit = CliKit.Open("dotnet-wrapper");
        string dotnet = ProcessRun.DotnetPath();
        string quoted = dotnet.Replace("'", "'\"'\"'", StringComparison.Ordinal);
        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string root = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
        Directory.CreateSymbolicLink(Path.Combine(kit.Folder, "packs"), Path.Combine(root, "packs"));
        string script = await kit.WriteAsync("dotnet", $"#!/bin/sh\n'{quoted}' \"$@\"\n", cancellationToken).ConfigureAwait(false);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string source = await kit.WriteAsync("main.agni", "fn main() -> Int { return 7 }", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["DOTNET_HOST_PATH"] = script };
        ProcessResult result = await ProcessRun.RunAsync(dotnet, [Agni.Program, "run", source], kit.Folder, environment, cancellationToken).ConfigureAwait(false);
        Check.Equal(7, result.ExitCode, result.Output + result.Error);
    }

    private static async Task Program_receives_original_environment(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("startup-environment");
        string source = await kit.WriteAsync("main.agni", """
            foreign "System.Environment" {
                fn GetEnvironmentVariable(name: Text) -> Result<Text?, ForeignError>
            }

            fn show(name: Text) {
                match GetEnvironmentVariable(name) {
                    Ok(Some(found)) => print("[{found}]")
                    Ok(None) => print("absent")
                    Err(_) => print("error")
                }
            }

            fn main() {
                show("DOTNET_STARTUP_HOOKS")
                show("AGNI_COMMAND_PROCESS")
            }
            """, cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["DOTNET_STARTUP_HOOKS"] = "",
            ["AGNI_COMMAND_PROCESS"] = "user:value",
        };
        ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, "run", source], kit.Folder, environment, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error);
        Check.Equal("[]\n[user:value]\n", result.Output.ReplaceLineEndings("\n"));
    }

    private static async Task Run_reports_program_results_and_leaves_no_files(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Sample, int ExitCode, string? Output, string? Error, bool ReadExpectedOutput, bool CheckFiles)[] rows =
        [
            ("hello output", "run-ok", "cli-hello.agni", 0, null, string.Empty, true, false),
            ("main return value", "run-exit", "cli-exit-code.agni", 7, "leaving with 7\n", null, false, false),
            ("runtime stop", "run-stop", "cli-stop.agni", 70, "before\n",
                "Agni stopped the program: division by zero in 7 / 0 at cli-stop.agni:7:15\n", false, false),
            ("no output files", "run-clean", "cli-hello.agni", 0, null, null, false, true),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.CopySampleAsync(row.Sample, cancellationToken).ConfigureAwait(false);
                string? expectedOutput = row.Output;
                if (row.ReadExpectedOutput)
                {
                    string sample = await File.ReadAllTextAsync(CliKit.SamplePath(row.Sample), cancellationToken).ConfigureAwait(false);
                    expectedOutput = string.Join("\n", CliKit.ExpectedLines(sample)) + "\n";
                }

                ProcessResult result = await kit.AgniAsync(cancellationToken, "run", row.Sample).ConfigureAwait(false);
                Check.Equal(row.ExitCode, result.ExitCode, "exit code: " + result.Error);
                if (expectedOutput is not null)
                {
                    Check.Equal(expectedOutput, result.Output, "standard output");
                }

                if (row.Error is not null)
                {
                    Check.Equal(row.Error, result.Error, "standard error");
                }

                if (row.CheckFiles)
                {
                    Check.SameItems([row.Sample], kit.FileNames(), "files beside the source");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Run_reports_diagnostics_and_program_stops(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Sample, string[] Args, int ExitCode, Func<ProcessResult, string>? DescribeExit, Action<CliKit, ProcessResult> CheckOutput)[] rows =
        [
            ("run of a file with errors exits 1 and runs nothing", "run-errors", "cli-type-error.agni", ["run", "cli-type-error.agni"], 1, null, static (_, result) =>
            {
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("error AGNI2005", result.Error);
                Check.Contains("cli-type-error.agni: 1 error.", result.Error);
            }),
            ("run in json reports the output and the exit code", "run-json", "cli-stop.agni", ["run", "cli-stop.agni", "--json"], 70, null, static (_, result) =>
            {
                Check.Equal(string.Empty, result.Error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                JsonElement root = doc.RootElement;
                Check.Equal("run", root.GetProperty("command").GetString(), "command");
                Check.Equal("ran", root.GetProperty("status").GetString(), "status");
                Check.Equal(70, root.GetProperty("exitCode").GetInt32(), "exitCode");
                Check.Equal("before\n", root.GetProperty("output").GetString()!.ReplaceLineEndings("\n"), "output");
                Check.Contains("Agni stopped the program: division by zero", root.GetProperty("error").GetString()!);
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.CopySampleAsync(row.Sample, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, result.ExitCode, row.DescribeExit?.Invoke(result) ?? "exit code");
                row.CheckOutput(kit, result);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
