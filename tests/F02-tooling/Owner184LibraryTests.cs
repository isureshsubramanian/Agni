using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Owner184LibraryTests
{
    private const string Library = "fn double(n: Int) -> Int {\n    return n * 2\n}\n";

    [Test(Smoke = true)]
    private static async Task D183_check_accepts_a_file_without_main(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-check");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "lib.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal("lib.agni: no errors.\n", result.Output, "standard output");
        Check.Equal(string.Empty, result.Error, "standard error");
    }

    [Test]
    private static async Task D183_check_json_accepts_a_file_without_main(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-check-json");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "lib.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("checked", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(0, doc.RootElement.GetProperty("problems").GetArrayLength(), "problems");
    }

    [Test(Smoke = true)]
    private static async Task D183_check_still_reports_real_errors_in_a_library(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-check-error");
        await kit.WriteAsync("lib.agni", "fn bad() -> Int {\n    return \"x\"\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains("1 error", result.Error);
        Check.DoesNotContain("no main", result.Error);
    }

    [Test(Smoke = true)]
    private static async Task D183_run_refuses_a_file_without_main(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-run");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Equal("lib.agni has no main, so there is nothing to run.\n", result.Error, "standard error");
    }

    [Test(Smoke = true)]
    private static async Task D183_build_refuses_a_file_without_main_and_writes_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-build");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal("lib.agni has no main, so there is no program to build. Use agni check or agni test for a library.\n", result.Error, "standard error");
        Check.Equal(1, kit.FileNames().Length, "no bin folder");
    }

    [Test]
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

    [Test]
    private static async Task D183_a_library_with_errors_reports_the_errors_not_the_missing_main(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("library-run-error");
        await kit.WriteAsync("lib.agni", "fn bad() -> Int {\n    return \"x\"\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.DoesNotContain("no main", result.Error);
    }

    [Test]
    private static async Task D183_two_mains_and_a_wrong_main_stay_errors_in_check(CancellationToken cancellationToken)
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
