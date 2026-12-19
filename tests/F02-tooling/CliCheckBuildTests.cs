using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class CliCheckBuildTests
{
    [Test(Smoke = true)]
    private static async Task Check_of_a_good_file_exits_0(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("check-ok");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "cli-hello.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Equal("cli-hello.agni: no errors.\n", result.Output, "standard output");
        Check.Equal(string.Empty, result.Error, "standard error");
        Check.SameItems(["cli-hello.agni"], kit.FileNames(), "check writes nothing");
    }

    [Test]
    private static async Task Check_of_a_file_with_errors_exits_1_and_shows_the_diagnostic(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("check-errors");
        await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "cli-type-error.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Contains("cli-type-error.agni:4:22: error AGNI2005: 'count' is declared as Int, but this is Text.", result.Error);
        Check.Contains("    let count: Int = \"three\"", result.Error);
        Check.Contains("cli-type-error.agni: 1 error.\n", result.Error);
    }

    [Test(Smoke = true)]
    private static async Task Check_with_errors_in_json_uses_the_diagnostic_format(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("check-json");
        await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "cli-type-error.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("check", root.GetProperty("command").GetString(), "command");
        Check.True(!root.GetProperty("ok").GetBoolean(), "ok is false");
        Check.Equal("errors", root.GetProperty("status").GetString(), "status");
        Check.Equal(1, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.Equal(1, root.GetProperty("formatVersion").GetInt32(), "formatVersion");
        JsonElement diagnostics = root.GetProperty("diagnostics");
        Check.Equal(1, diagnostics.GetArrayLength(), "diagnostic count");
        Check.Equal("AGNI2005", diagnostics[0].GetProperty("code").GetString(), "code");
        Check.Equal("error", diagnostics[0].GetProperty("severity").GetString(), "severity");
        Check.Equal(4, diagnostics[0].GetProperty("start").GetProperty("line").GetInt32(), "line");
        Check.Equal(22, diagnostics[0].GetProperty("start").GetProperty("column").GetInt32(), "column");
    }

    [Test]
    private static async Task Check_of_a_good_file_in_json(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("check-json-ok");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "--json", "check", "cli-hello.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.True(doc.RootElement.GetProperty("ok").GetBoolean(), "ok");
        Check.Equal("checked", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(0, doc.RootElement.GetProperty("diagnostics").GetArrayLength(), "no diagnostics");
    }

    [Test(Smoke = true)]
    private static async Task Build_writes_the_program_its_debug_file_its_settings_and_the_runtime(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("build-ok");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal($"Built cli-hello.agni into {Path.Combine("bin", "cli-hello.dll")}.\n", result.Output, "standard output");
        string bin = Path.Combine(kit.Folder, "bin");
        Check.SameItems(
            ["Agni.Runtime.dll", "cli-hello.dll", "cli-hello.pdb", "cli-hello.runtimeconfig.json"],
            Directory.EnumerateFiles(bin).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToList(),
            "files in bin");
        string sample = await File.ReadAllTextAsync(CliKit.SamplePath("cli-hello.agni"), cancellationToken).ConfigureAwait(false);
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Path.Combine(bin, "cli-hello.dll")], kit.Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "the built program's exit code");
        Check.Equal(string.Join("\n", CliKit.ExpectedLines(sample)) + "\n", run.Output.ReplaceLineEndings("\n"), "the built program's output");
    }

    [Test(Smoke = true)]
    private static async Task Build_writes_nothing_when_the_file_has_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("build-errors");
        await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-type-error.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Contains("error AGNI2005", result.Error);
        Check.SameItems(["cli-type-error.agni"], kit.FileNames(), "nothing written");
    }

    [Test]
    private static async Task Build_in_json_names_the_written_files(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("build-json");
        await kit.CopySampleAsync("cli-exit-code.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-exit-code.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("build", root.GetProperty("command").GetString(), "command");
        Check.Equal("built", root.GetProperty("status").GetString(), "status");
        JsonElement files = root.GetProperty("files");
        foreach (string name in new[] { "program", "debug", "runtimeConfig", "runtimeLibrary" })
        {
            Check.True(File.Exists(files.GetProperty(name).GetString()), name + " exists");
        }

        Check.True(files.GetProperty("program").GetString()!.EndsWith(Path.Combine("bin", "cli-exit-code.dll"), StringComparison.Ordinal), "program path");
    }

    [Test]
    private static async Task A_missing_file_or_a_file_that_is_not_agni_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("usage");
        await kit.WriteAsync("notes.txt", "hello", cancellationToken).ConfigureAwait(false);
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "build", "nothere.agni").ConfigureAwait(false);
        Check.Equal(2, missing.ExitCode, "missing file");
        Check.Contains("The file 'nothere.agni' was not found.", missing.Error);
        ProcessResult wrong = await kit.AgniAsync(cancellationToken, "check", "notes.txt").ConfigureAwait(false);
        Check.Equal(2, wrong.ExitCode, "not an Agni file");
        Check.Contains("'notes.txt' is not an Agni file: Agni files end in .agni.", wrong.Error);
        ProcessResult two = await kit.AgniAsync(cancellationToken, "fmt", "a.agni", "b.agni").ConfigureAwait(false);
        Check.Equal(2, two.ExitCode, "two files");
        Check.Contains("'agni fmt' takes one .agni file and nothing after it, but 'b.agni' came after 'a.agni'.", two.Error);
        Check.True(!two.Error.Contains("Agni programs cannot read extra words yet.", StringComparison.Ordinal), "only run gives the program reason");
        Check.SameItems(["notes.txt"], kit.FileNames(), "nothing written");
    }

    [Test(Smoke = true)]
    private static async Task Commands_that_are_not_built_still_answer_3(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("not-built");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        string[][] lines =
        [
            ["new", "shop"],
            ["test"],
            ["verify", "cli-hello.agni", "--bounded", "3"],
            ["contracts"],
            ["build"],
            ["fmt", "."],
        ];
        foreach (string[] line in lines)
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, line).ConfigureAwait(false);
            Check.Equal(3, result.ExitCode, string.Join(' ', line));
            Check.Contains("is not built yet", result.Error);
        }

        ProcessResult project = await kit.AgniAsync(cancellationToken, "build").ConfigureAwait(false);
        Check.Contains("Today it works on one file, as in 'agni build hello.agni'.", project.Error);
        Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
    }

    [Test]
    private static async Task Help_of_a_built_command_says_what_works(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("help");
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "--help").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Status: works on one .agni file", result.Output);
        Check.Contains("70 when Agni stopped the program", result.Output);
        Check.Contains("Ctrl+C gives 130", result.Output);
    }
}
