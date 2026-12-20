using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Foreign;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Parallel;

internal static class ParallelSamplesTests
{
    private const string SectionHeading = "## Parallel work: `await parallel`";
    private const string CodeStart = "```agni\n";
    private const string CodeEnd = "```";

    public static string SamplesFolder => Path.Combine(Repo.Root, "tests", "F31-parallel", "Samples");

    public static Task<string> SampleAsync(string fileName, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(SamplesFolder, fileName), cancellationToken);

    [Test(Smoke = true)]
    private static async Task Samples_check_and_run(CancellationToken cancellationToken)
    {
        (string File, string Output, bool Sorted, int ExitCode, string? Stop)[] rows =
        [
            ("parallel-async-items.agni", "10 20 35\n[9, 1, 4] [3, 1, 2]\nnote 1\nnote 2\n", true, 0, null),
            ("parallel-failures.agni", "a failed: negative -1\nb 8\n", false, 0, null),
            ("parallel-owned.agni", "350 3 16\n", false, 0, null),
            ("parallel-stop.agni", string.Empty, false, 70, "Agni stopped the program: division by zero in 100 / 0 at parallel-stop.agni:2:18"),
            ("s6-total-and-count.agni", "18\n", false, 0, null),
            ("s9-parallel-for-in-order.agni", "1000 true 0 1 998001\n", false, 0, null),
        ];

        string[] onDisk = [.. Directory.EnumerateFiles(SamplesFolder, "*.agni", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        Check.SameItems([.. rows.Select(static row => row.File).Order(StringComparer.Ordinal)], onDisk, "every sample in Samples/ has a row; Samples/stress/ belongs to the stress test");

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.File, async token =>
            {
                string source = (await SampleAsync(row.File, token).ConfigureAwait(false)).ReplaceLineEndings("\n");
                CoreKit.Run interpreted = await BindingKit.InterpretAsync(source, row.File, token).ConfigureAwait(false);
                Check.Equal(row.Output, Lines(interpreted.Output, row.Sorted), "what the interpreter printed");
                Check.Equal(row.ExitCode, interpreted.Result.ExitCode ?? -1, "interpreter exit code. " + interpreted.Result.StopMessage);
                Check.Equal(row.Stop is null ? null : row.Stop + "\n", interpreted.Result.StopMessage, "interpreter stop message");

                using CodeGenKit kit = CodeGenKit.Open("f31sample");
                ProgramFiles files = await kit.CompileOrFailAsync(source, row.File, token).ConfigureAwait(false);
                ProcessResult run = await kit.RunAsync(files, token).ConfigureAwait(false);
                Check.Equal(row.Output, Lines(run.Output, row.Sorted), "what the compiled program printed");
                Check.Equal(row.ExitCode, run.ExitCode, "compiled exit code. " + run.Error);
                Check.Equal(row.Stop is null ? string.Empty : row.Stop + "\n", run.Error.ReplaceLineEndings("\n"), "compiled stop message");
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Kit_examples_compile(CancellationToken cancellationToken)
    {
        string language = await KitFiles.ReadTextAsync(KitFiles.LanguagePath, cancellationToken).ConfigureAwait(false);
        string[] examples = SectionExamples(language, SectionHeading);
        Check.True(examples.Length > 0, "the 'Parallel work' section of LANGUAGE.md holds at least one example");
        GrammarReader grammar = KitFiles.Grammar();

        for (int i = 0; i < examples.Length; i++)
        {
            string example = examples[i];
            await TestRows.RunAsync($"example {i + 1}", async token =>
            {
                GrammarVerdict verdict = grammar.Read(example);
                Check.True(verdict.Accepted, "grammar.ebnf accepts the example: " + verdict.Reason);
                await BindingKit.AcceptedAsync(example, token, "kit-parallel.agni").ConfigureAwait(false);
                using CodeGenKit kit = CodeGenKit.Open("f31kit");
                ProgramFiles files = await kit.CompileOrFailAsync(example, "kit-parallel.agni", token).ConfigureAwait(false);
                ProcessResult run = await kit.RunAsync(files, token).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
                Check.Equal(string.Empty, run.Error, "standard error");
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static string[] SectionExamples(string language, string heading)
    {
        int start = language.IndexOf(heading + "\n", StringComparison.Ordinal);
        Check.True(start >= 0, "LANGUAGE.md has the heading " + heading);
        int end = language.IndexOf("\n## ", start + heading.Length, StringComparison.Ordinal);
        string section = end < 0 ? language[start..] : language[start..end];
        var examples = new List<string>();
        int at = section.IndexOf(CodeStart, StringComparison.Ordinal);
        while (at >= 0)
        {
            int codeStart = at + CodeStart.Length;
            int close = section.IndexOf("\n" + CodeEnd, codeStart - 1, StringComparison.Ordinal);
            Check.True(close >= 0, "every example in the section is closed");
            examples.Add(section[codeStart..(close + 1)]);
            at = section.IndexOf(CodeStart, close + 1 + CodeEnd.Length, StringComparison.Ordinal);
        }

        return [.. examples];
    }

    private static string Lines(string output, bool sorted)
    {
        string text = output.ReplaceLineEndings("\n");
        if (!sorted)
        {
            return text;
        }

        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Array.Sort(lines, StringComparer.Ordinal);
        return string.Concat(lines.Select(static line => line + "\n"));
    }
}
