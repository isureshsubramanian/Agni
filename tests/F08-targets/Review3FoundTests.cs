using Agni.Emit;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Targets;

internal static class Review3FoundTests
{
    private const string DecimalsThroughDotNet =
        "foreign \"System.Convert\" {\n    fn ToString(v: Float) -> Text\n}\n\n"
        + "foreign \"System.Double\" {\n    fn Parse(s: Text) -> Float\n}\n\n"
        + "fn main() {\n    print(ToString(1.5))\n    print(\"{Parse(\"2.5\")}\")\n}\n";

    [Test(FullGate = true)]
    private static async Task Compiled_program_gives_the_same_decimals_in_every_country(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("review3-culture");
        ProgramFiles files = await kit.CompileOrFailAsync(DecimalsThroughDotNet, "culture.agni", cancellationToken).ConfigureAwait(false);
        var german = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["LC_ALL"] = "de_DE.UTF-8",
            ["LANG"] = "de_DE.UTF-8",
        };
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], kit.Folder, german, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("1.5\n2.5\n", run.Output.ReplaceLineEndings("\n"), "the compiled program prints what the reference interpreter prints, whatever the computer's country");
    }
}
