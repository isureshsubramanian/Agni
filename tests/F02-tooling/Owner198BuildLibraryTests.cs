using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Owner198BuildLibraryTests
{
    private const string Library = "fn double(n: Int) -> Int {\n    return n * 2\n}\n";

    [Test(Smoke = true)]
    private static async Task D197_build_says_there_is_no_program_to_build(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("owner198-build");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal("lib.agni has no main, so there is no program to build. Use agni check or agni test for a library.\n", result.Error, "standard error");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Equal(1, kit.FileNames().Length, "no bin folder");
    }

    [Test]
    private static async Task D197_run_keeps_its_own_wording(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("owner198-run");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "lib.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal("lib.agni has no main, so there is nothing to run.\n", result.Error, "standard error");
    }

    [Test]
    private static async Task D197_build_json_carries_the_same_sentence(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("owner198-build-json");
        await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "lib.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(
            "lib.agni has no main, so there is no program to build. Use agni check or agni test for a library.",
            doc.RootElement.GetProperty("problems")[0].GetString(),
            "problem");
    }
}
