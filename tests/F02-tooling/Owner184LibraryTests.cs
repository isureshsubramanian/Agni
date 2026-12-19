using System.Text.Json;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Tooling;

internal static class Owner184LibraryTests
{
    private const string Library = "fn double(n: Int) -> Int {\n    return n * 2\n}\n";

    internal static async Task Check_reports_library_status_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Source, string[] Args, int ExitCode, Action<ProcessResult> CheckReport)[] rows =
        [
            ("valid library", "library-check", Library, ["check", "lib.agni"], 0, static result =>
            {
                Check.Equal("lib.agni: no errors.\n", result.Output, "standard output");
                Check.Equal(string.Empty, result.Error, "standard error");
            }),
            ("valid library JSON", "library-check-json", Library, ["check", "lib.agni", "--json"], 0, static result =>
            {
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                Check.Equal("checked", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(0, doc.RootElement.GetProperty("problems").GetArrayLength(), "problems");
            }),
            ("library diagnostic", "library-check-error", "fn bad() -> Int {\n    return \"x\"\n}\n", ["check", "lib.agni"], 1,
                static result =>
                {
                    Check.Contains("1 error", result.Error);
                    Check.DoesNotContain("no main", result.Error);
                }),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.WriteAsync("lib.agni", row.Source, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, result.ExitCode, "exit code: " + result.Error);
                row.CheckReport(result);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Running_and_building_libraries(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Run and build refusals", Run_and_build_refuse_libraries),
                ("JSON failure status", D183_run_and_build_json_say_not_built_and_errors),
                ("Library with errors", D183_a_library_with_errors_reports_the_errors_not_the_missing_main),
                ("Library refusal explanation", Owner198BuildLibraryTests.Run_and_build_explain_why_a_library_is_not_a_program),
                ("Same explanation in JSON", Owner198BuildLibraryTests.D197_build_json_carries_the_same_sentence),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Run_and_build_refuse_libraries(CancellationToken cancellationToken)
    {
        (string Label, string Command, string Error, bool CheckFiles)[] rows =
        [
            ("run library", "run", "lib.agni has no main, so there is nothing to run.\n", false),
            ("build library", "build",
                "lib.agni has no main, so there is no program to build. Use agni check or agni test for a library.\n", true),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open("library-" + row.Command);
                await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, row.Command, "lib.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Equal(row.Error, result.Error, "standard error");
                if (row.CheckFiles)
                {
                    Check.Equal(1, kit.FileNames().Length, "no bin folder");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task D183_run_and_build_json_say_not_built_and_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-json");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "lib.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, run.ExitCode, "run exit code");
        using JsonDocument runDoc = JsonDocument.Parse(run.Output);
        Check.Equal("not-built", runDoc.RootElement.GetProperty("status").GetString(), "run status");
        Check.Equal("lib.agni has no main, so there is nothing to run.", runDoc.RootElement.GetProperty("problems")[0].GetString(), "run problem");
        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", "lib.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, build.ExitCode, "build exit code");
        using JsonDocument buildDoc = JsonDocument.Parse(build.Output);
        Check.Equal("errors", buildDoc.RootElement.GetProperty("status").GetString(), "build status");
    }

    private static async Task D183_a_library_with_errors_reports_the_errors_not_the_missing_main(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-run-error");
        await kit.WriteAsync("lib.agni", "fn bad() -> Int {\n    return \"x\"\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.DoesNotContain("no main", result.Error);
    }

    internal static async Task D183_two_mains_and_a_wrong_main_stay_errors_in_check(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("main-shape");
        await kit.WriteAsync("two.agni", "fn main() {\n}\n\nfn main() {\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("wrong.agni", "fn main(n: Int) {\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult two = await kit.AgniAsync(cancellationToken, "check", "two.agni").ConfigureAwait(false);
        Check.Equal(1, two.ExitCode, "two mains exit code");
        ProcessResult wrong = await kit.AgniAsync(cancellationToken, "check", "wrong.agni").ConfigureAwait(false);
        Check.Equal(1, wrong.ExitCode, "wrong main exit code");
        Check.Contains("'main' takes no parameters.", wrong.Error);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "wrong.agni").ConfigureAwait(false);
        Check.Equal(1, run.ExitCode, "run wrong main exit code");
        Check.DoesNotContain("no main", run.Error);
    }
}
