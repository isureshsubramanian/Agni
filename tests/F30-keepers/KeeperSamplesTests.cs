using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Foreign;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Parallel;

namespace Agni.Tests.Keepers;

internal static class KeeperSamplesTests
{
    private const string SectionHeading = "## Keepers: `keeper` and `with`";

    public static string SamplesFolder => Path.Combine(Repo.Root, "tests", "F30-keepers", "Samples");

    public static async Task<string> SampleAsync(string fileName, CancellationToken cancellationToken) =>
        (await File.ReadAllTextAsync(Path.Combine(SamplesFolder, fileName), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");

    [Test(Smoke = true)]
    private static async Task Samples_check_and_run(CancellationToken cancellationToken)
    {
        (string File, string[] Outputs, string[] Notes, int ExitCode, string? Stop)[] rows =
        [
            ("s1-sell.agni", ["true false\n", "false true\n"], [], 0, null),
            ("s2-unguarded.agni", ["7\n"], [], 0, null),
            ("s3-list-limit.agni", ["100 100\n"], ["AGNI2903"], 0, null),
            ("s4-keeper-function.agni", ["true false 6\n"], [], 0, null),
            ("s5-early-return.agni", ["done\ntoo large\nover the limit\ndone\n"], [], 0, null),
            ("s7-bad-start.agni", [string.Empty], [], 70, "Agni stopped the program: a new stock broke its promise invariant on_hand >= 0 at s7-bad-start.agni:7:17"),
        ];

        string[] onDisk = [.. Directory.EnumerateFiles(SamplesFolder, "*.agni", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        Check.SameItems([.. rows.Select(static row => row.File).Order(StringComparer.Ordinal)], onDisk, "every sample at the top of Samples/ has a row; the folders below it belong to other tests");

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.File, async token =>
            {
                string source = await SampleAsync(row.File, token).ConfigureAwait(false);
                CheckedFile file = await BindingKit.CheckAsync(source, token, row.File).ConfigureAwait(false);
                Check.Equal(string.Join(",", row.Notes), string.Join(",", file.AllDiagnostics.Select(static d => d.Code)), "the only diagnostics are the expected notes:\n" + DiagnosticText.Format(file.AllDiagnostics));

                CoreProgram program = CoreLowering.Lower(file);
                using var output = new StringWriter();
                output.NewLine = "\n";
                CoreRunResult result = await CoreInterpreter.RunMainAsync(program, output, null, token).ConfigureAwait(false);
                Check.Equal(row.Outputs[0], output.ToString(), "what the interpreter printed: it runs parallel items one after another, in written order");
                Check.Equal(row.ExitCode, result.ExitCode ?? -1, "interpreter exit code. " + result.StopMessage);
                Check.Equal(row.Stop is null ? null : row.Stop + "\n", result.StopMessage, "interpreter stop message");

                using CodeGenKit kit = CodeGenKit.Open("f30sample");
                ProgramFiles files = await kit.CompileOrFailAsync(source, row.File, token).ConfigureAwait(false);
                ProcessResult run = await kit.RunAsync(files, token).ConfigureAwait(false);
                string printed = run.Output.ReplaceLineEndings("\n");
                Check.True(row.Outputs.Contains(printed), "what the compiled program printed is one of the expected outputs: " + printed);
                Check.Equal(row.ExitCode, run.ExitCode, "compiled exit code. " + run.Error);
                Check.Equal(row.Stop is null ? string.Empty : row.Stop + "\n", run.Error.ReplaceLineEndings("\n"), "compiled stop message");
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Kit_examples_compile(CancellationToken cancellationToken)
    {
        string language = await KitFiles.ReadTextAsync(KitFiles.LanguagePath, cancellationToken).ConfigureAwait(false);
        string[] examples = ParallelSamplesTests.SectionExamples(language, SectionHeading);
        Check.True(examples.Length > 0, "the 'Keepers' section of LANGUAGE.md holds at least one example");
        GrammarReader grammar = KitFiles.Grammar();

        for (int i = 0; i < examples.Length; i++)
        {
            string example = examples[i];
            await TestRows.RunAsync($"example {i + 1}", async token =>
            {
                GrammarVerdict verdict = grammar.Read(example);
                Check.True(verdict.Accepted, "grammar.ebnf accepts the example: " + verdict.Reason);
                await BindingKit.AcceptedAsync(example, token, "kit-keepers.agni").ConfigureAwait(false);
                using CodeGenKit kit = CodeGenKit.Open("f30kit");
                ProgramFiles files = await kit.CompileOrFailAsync(example, "kit-keepers.agni", token).ConfigureAwait(false);
                ProcessResult run = await kit.RunAsync(files, token).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
                Check.Equal(string.Empty, run.Error, "standard error");
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
