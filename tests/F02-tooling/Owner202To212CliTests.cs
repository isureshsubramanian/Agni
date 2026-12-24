using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Owner202To212CliTests
{
    private const string HookVariable = "AGNI_TEST_INTERNAL_ERROR";

    private static async Task<(int ExitCode, byte[] Output, byte[] Error)> RawAsync(
        string folder,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Agni.Program);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach ((string name, string value) in environment)
            {
                start.Environment[name] = value;
            }
        }

        using var process = new Process { StartInfo = start };
        process.Start();
        process.StandardInput.Close();
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        Task copyOutput = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        Task copyError = process.StandardError.BaseStream.CopyToAsync(error, cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(copyOutput, copyError).ConfigureAwait(false);
        return (process.ExitCode, output.ToArray(), error.ToArray());
    }

    private static void IsPlainUtf8(byte[] bytes, string what)
    {
        Check.True(bytes.Length < 3 || bytes[0] != 0xEF || bytes[1] != 0xBB || bytes[2] != 0xBF, what + " starts with no byte-order mark (D-201)");
        Check.True(Array.IndexOf(bytes, (byte)'\r') < 0, what + " has no carriage return, only line feeds (D-202)");
    }

    [Test]
    private static async Task Cli_output_preserves_the_expected_bytes(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string[] Args, int ExitCode, string? Source, Action<byte[], byte[]> CheckBytes)[] rows =
        [
            ("Agni help", "d202-own-output", ["--help"], 0, null, static (output, _) =>
            {
                IsPlainUtf8(output, "agni --help");
                Check.True(output.Length > 0 && output[^1] == (byte)'\n', "the help ends with a line feed");
            }),
            ("program output", "d202-run-bytes", ["run", "bytes.agni"], 0,
                "fn main() {\n    print(\"caf\u00e9 \u2713 \u0928\u092e\u0938\u094d\u0924\u0947\")\n    print(\"two\")\n}\n",
                static (output, _) =>
                {
                    Check.Equal(
                        Convert.ToHexString(new UTF8Encoding(false).GetBytes("caf\u00e9 \u2713 \u0928\u092e\u0938\u094d\u0924\u0947\ntwo\n")),
                        Convert.ToHexString(output),
                        "the exact bytes of the program's output (D-201, D-202)");
                }),
            ("program stop", "d202-run-stop", ["run", "stop.agni"], 70,
                "fn main() {\n    let total = 0\n    assert total > 0\n}\n",
                static (output, error) =>
                {
                    Check.Equal(0, output.Length, "nothing on standard output");
                    IsPlainUtf8(error, "the stop message");
                    Check.Equal("Agni stopped the program: assert failed in total > 0 at stop.agni:3:5\n", Encoding.UTF8.GetString(error), "standard error");
                }),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                if (row.Source is string source)
                {
                    await kit.WriteAsync(row.Args[1], source, cancellationToken).ConfigureAwait(false);
                }

                (int code, byte[] output, byte[] error) = await RawAsync(kit.Folder, null, cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, code, "exit code. " + Encoding.UTF8.GetString(error));
                row.CheckBytes(output, error);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(FullGate = true)]
    private static Task Internal_error_reporting(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plain internal error, details and exit code", Internal_error_gives_one_plain_line_saves_the_details_and_exits_70),
                ("internal error with json gives one valid json answer", Internal_error_with_json_gives_one_valid_json_answer),
                ("internal error before command selection", Internal_error_before_a_command_is_known_still_answers_plainly),
            ],
            cancellationToken);

    private static async Task Internal_error_gives_one_plain_line_saves_the_details_and_exits_70(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d203-internal-error");
        await kit.WriteAsync("hello.agni", "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { [HookVariable] = "check" };
        (int code, byte[] output, byte[] error) = await RawAsync(kit.Folder, environment, cancellationToken, "check", "hello.agni").ConfigureAwait(false);
        Check.Equal(70, code, "exit code (D-203)");
        Check.Equal(0, output.Length, "nothing on standard output");
        IsPlainUtf8(error, "the internal-error message");
        string[] lines = Encoding.UTF8.GetString(error).Split('\n');
        Check.Equal(3, lines.Length, "two lines, each ending in a line feed: " + Encoding.UTF8.GetString(error));
        Check.Equal(
            "agni has a bug (internal error): InvalidOperationException: test hook " + HookVariable + " asked for an internal error: check. Please report it.",
            lines[0],
            "the first line");
        const string SavedTo = "The full details were saved to ";
        Check.True(lines[1].StartsWith(SavedTo, StringComparison.Ordinal) && lines[1].EndsWith('.'), "the second line names the file: " + lines[1]);
        string path = lines[1][SavedTo.Length..^1];
        try
        {
            Check.True(File.Exists(path), "the details file exists: " + path);
            string tempFolder = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            Check.Equal(tempFolder, Path.GetDirectoryName(Path.GetFullPath(path)), "the details are in the system temp folder");
            string details = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            Check.Contains("System.InvalidOperationException", details);
            Check.Contains("Command line: agni check hello.agni", details);
            Check.DoesNotContain("Unhandled exception", Encoding.UTF8.GetString(error));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task Internal_error_with_json_gives_one_valid_json_answer(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d203-internal-error-json");
        await kit.WriteAsync("hello.agni", "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { [HookVariable] = "1" };
        foreach (string[] command in new string[][] { ["build", "hello.agni"], ["mcp"] })
        {
            await CheckJsonInternalErrorAsync(kit.Folder, environment, command, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CheckJsonInternalErrorAsync(string folder, Dictionary<string, string> environment,
        string[] command, CancellationToken cancellationToken)
    {
        (int code, byte[] output, byte[] error) = await RawAsync(folder, environment, cancellationToken, [.. command, "--json"]).ConfigureAwait(false);
        Check.Equal(70, code, "exit code (D-203)");
        Check.Equal(0, error.Length, "nothing on standard error: " + Encoding.UTF8.GetString(error));
        IsPlainUtf8(output, "the JSON answer");
        string text = Encoding.UTF8.GetString(output);
        Check.True(text.EndsWith('\n') && text.IndexOf('\n', StringComparison.Ordinal) == text.Length - 1, "one line of JSON: " + text);
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement;
        Check.Equal(command[0], root.GetProperty("command").GetString(), "command");
        Check.Equal(false, root.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal("internal-error", root.GetProperty("status").GetString(), "status");
        Check.Equal(70, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.True(
            root.GetProperty("message").GetString()!.StartsWith("agni has a bug (internal error): ", StringComparison.Ordinal),
            "message");
        string path = root.GetProperty("details").GetString()!;
        try
        {
            Check.True(File.Exists(path), "the details file exists: " + path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task Internal_error_before_a_command_is_known_still_answers_plainly(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d203-internal-error-early");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { [HookVariable] = "1" };
        (int code, byte[] output, byte[] error) = await RawAsync(kit.Folder, environment, cancellationToken, "--version").ConfigureAwait(false);
        Check.Equal(70, code, "exit code (D-203)");
        Check.Equal(0, output.Length, "nothing on standard output");
        string text = Encoding.UTF8.GetString(error);
        Check.True(text.StartsWith("agni has a bug (internal error): ", StringComparison.Ordinal), "the plain line: " + text);
        string path = text.Split('\n')[1]["The full details were saved to ".Length..^1];
        File.Delete(path);
    }

    internal static Task Help_names_exit_code_70_for_an_internal_error(CancellationToken cancellationToken)
    {
        Check.Contains("internal error", AgniCommandLine.TopHelp());
        return Task.CompletedTask;
    }
}
