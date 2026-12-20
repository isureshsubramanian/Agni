using System.Text.Json;
using Agni.Diagnostics;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Tooling;

internal static class CliCheckBuildTests
{
    [Test(Smoke = true)]
    private static Task Check_and_build_command_invocations(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check and build single files", Check_and_build_single_files),
                ("check and build command forms", Check_and_build_command_forms),
            ],
            cancellationToken);

    private static Task Check_and_build_single_files(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Check results", Check_reports_success_and_diagnostics),
                ("Build results", Build_writes_outputs_only_for_a_valid_program),
                ("Library status", Owner184LibraryTests.Check_reports_library_status_and_diagnostics),
                ("Invalid main declarations", Owner184LibraryTests.D183_two_mains_and_a_wrong_main_stay_errors_in_check),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Check_reports_success_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Sample, string[] Args, int ExitCode, Func<ProcessResult, string>? DescribeExit, Action<CliKit, ProcessResult> CheckOutput)[] rows =
        [
            ("check of a good file exits 0", "check-ok", "cli-hello.agni", ["check", "cli-hello.agni"], 0, null, static (kit, result) =>
            {
                Check.Equal("cli-hello.agni: no errors.\n", result.Output, "standard output");
                Check.Equal(string.Empty, result.Error, "standard error");
                Check.SameItems(["cli-hello.agni"], kit.FileNames(), "check writes nothing");
            }),
            ("check of a file with errors exits 1 and shows the diagnostic", "check-errors", "cli-type-error.agni", ["check", "cli-type-error.agni"], 1, null, static (_, result) =>
            {
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("cli-type-error.agni:4:22: error AGNI2005: 'count' is declared as Int, but this is Text.", result.Error);
                Check.Contains("    let count: Int = \"three\"", result.Error);
                Check.Contains("cli-type-error.agni: 1 error.\n", result.Error);
            }),
            ("check with errors in json uses the diagnostic format", "check-json", "cli-type-error.agni", ["check", "cli-type-error.agni", "--json"], 1, null, static (_, result) =>
            {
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
            }),
            ("check of a good file in json", "check-json-ok", "cli-hello.agni", ["--json", "check", "cli-hello.agni"], 0, null, static (_, result) =>
            {
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                Check.True(doc.RootElement.GetProperty("ok").GetBoolean(), "ok");
                Check.Equal("checked", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(0, doc.RootElement.GetProperty("diagnostics").GetArrayLength(), "no diagnostics");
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

    private static async Task Build_writes_outputs_only_for_a_valid_program(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("paths typed with the platform separator are shown with forward slashes", static async cancellationToken =>
            {
                Check.Equal(OperatingSystem.IsWindows() ? "sub/app.agni" : "sub\\app.agni", ShownPaths.Slashes("sub\\app.agni"), "a backslash is a separator only on Windows");
                using CliKit kit = CliKit.Open("build-sub");
                Directory.CreateDirectory(Path.Combine(kit.Folder, "sub"));
                await kit.WriteAsync(Path.Combine("sub", "shop.agni"), new string('/', 2) + " Gives the price.\npub fn price() -> Int {\n    return 4\n}\n", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync(Path.Combine("sub", "app.agni"), "use shop\n\nfn main() {\n    print(\"{shop.price()}\")\n}\n", cancellationToken).ConfigureAwait(false);
                string typed = Path.Combine("sub", "app.agni");
                ProcessResult built = await kit.AgniAsync(cancellationToken, "build", typed).ConfigureAwait(false);
                Check.Equal(0, built.ExitCode, "exit code: " + built.Error);
                Check.Equal("Built sub/app.agni into sub/bin/app.dll.\n", built.Output, "standard output");
                await kit.WriteAsync(Path.Combine("sub", "shop.agni"), new string('/', 2) + " Gives the price.\npub fn price() -> Int {\n    return true\n}\n", cancellationToken).ConfigureAwait(false);
                ProcessResult broken = await kit.AgniAsync(cancellationToken, "check", typed).ConfigureAwait(false);
                Check.Equal(1, broken.ExitCode, "exit code of a broken imported module");
                Check.Contains("/sub/shop.agni:3:", broken.Error + broken.Output);
                Check.DoesNotContain("\\", broken.Error + broken.Output);
                ProcessResult json = await kit.AgniAsync(cancellationToken, "check", typed, "--json").ConfigureAwait(false);
                Check.Contains("/sub/shop.agni\"", json.Output);
                Check.DoesNotContain("\\\\shop.agni", json.Output);
                ProcessResult msbuild = await kit.AgniAsync(cancellationToken, "build", typed, "--msbuild").ConfigureAwait(false);
                Check.Contains(ShownPaths.Slashes(Path.Combine(kit.Folder, "sub", "shop.agni")) + "(3,", msbuild.Error.Replace("/private" + kit.Folder, kit.Folder, StringComparison.Ordinal));
            }),
            ("build writes the program its debug file its settings and the runtime", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-ok");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Equal("Built cli-hello.agni into bin/cli-hello.dll.\n", result.Output, "standard output");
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
            }),
            ("build writes nothing when the file has errors", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-errors");
                await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-type-error.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("error AGNI2005", result.Error);
                Check.SameItems(["cli-type-error.agni"], kit.FileNames(), "nothing written");
            }),
            ("build in json names the written files", static async cancellationToken =>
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
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static Task Check_and_build_command_forms(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Missing or invalid files", A_missing_file_or_a_file_that_is_not_agni_is_a_usage_error),
                ("Unavailable commands", Commands_that_are_not_built_still_answer_3),
                ("Help for built commands", Help_of_a_built_command_says_what_works),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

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

    private static async Task Commands_that_are_not_built_still_answer_3(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("not-built");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        string[][] lines =
        [
            ["test"],
            ["contracts"],
            ["build"],
            ["fmt", "."],
            ["verify", "--bounded", "8"],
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
