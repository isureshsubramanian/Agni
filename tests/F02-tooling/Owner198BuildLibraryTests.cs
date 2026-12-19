using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Owner198BuildLibraryTests
{
    private const string Library = "fn double(n: Int) -> Int {\n    return n * 2\n}\n";

    [Test(Smoke = true)]
    private static async Task Run_and_build_explain_why_a_library_is_not_a_program(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Command, string Error, bool CheckOutputs)[] rows =
        [
            ("build library", "owner198-build", "build",
                "lib.agni has no main, so there is no program to build. Use agni check or agni test for a library.\n", true),
            ("run library", "owner198-run", "run", "lib.agni has no main, so there is nothing to run.\n", false),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.WriteAsync("lib.agni", Library, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, row.Command, "lib.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(row.Error, result.Error, "standard error");
                if (row.CheckOutputs)
                {
                    Check.Equal(string.Empty, result.Output, "standard output");
                    Check.Equal(1, kit.FileNames().Length, "no bin folder");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
