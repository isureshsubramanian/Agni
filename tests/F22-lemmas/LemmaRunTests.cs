using Agni.Core;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Lemmas;

internal static class LemmaRunTests
{
    [Test(Smoke = true)]
    private static async Task Proof_constructs_are_erased_at_runtime(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("lemma declaration and call", static async rowToken =>
            {
                string source = await LemmaKit.SampleAsync("fast-equals-simple", rowToken).ConfigureAwait(false);
                CoreProgram program = CoreKit.Lower(source, "f22.agni");
                Check.True(program.FindFunction("same_double") is null, "the lemma is not a function that runs");
                Check.Equal("same_double", program.Lemmas.First(static l => l.IsLemma).Name, "the lemma is kept for the prover");
                CoreKit.Run run = await CoreKit.RunAsync(source, rowToken, path: "f22.agni").ConfigureAwait(false);
                CoreKit.Finished(run);
                Check.Equal("42 42\n", run.Output, "output");
            }),
            ("calc and hole", static async rowToken =>
            {
                CoreKit.Run run = await CoreKit.RunAsync(
                    "fn f(a: Int) -> Int {\n    calc { a + 0 == a }\n    ??\n    return a\n}\n\nfn main() {\n    print(\"{f(7)}\")\n}\n", rowToken).ConfigureAwait(false);
                CoreKit.Finished(run);
                Check.Equal("7\n", run.Output, "output");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Build_and_run_work_on_a_file_with_lemmas(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f22-build");
        string source = await LemmaKit.SampleAsync("fast-equals-simple", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("double.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "double.agni").ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "run exit code. " + run.Error);
        Check.Equal("42 42\n", run.Output, "run output");
        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", "double.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, build.ExitCode, "build exit code. " + build.Error + build.Output);
    }
}
