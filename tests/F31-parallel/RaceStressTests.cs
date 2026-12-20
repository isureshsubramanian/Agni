using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Parallel;

internal static class RaceStressTests
{
    private const int RunsPerSample = 20;

    [Test]
    private static async Task Parallel_programs_give_the_same_results_every_run(CancellationToken cancellationToken)
    {
        (string File, string[] Lines)[] rows =
        [
            ("stress-mixed-async.agni",
                [
                    "quiet 91",
                    "loud 91",
                    "a 91",
                    "b 91",
                    "c 91",
                    "results 91 91 [5, 14, 30, 55, 91]",
                ]),
            ("stress-records.agni",
                [
                    "extra 1: 4 items, 2 prices, total 54",
                    "extra 2: 5 items, 3 prices, total 57",
                    "extra 3: 6 items, 4 prices, total 63",
                    "texts [\"extra 100: 103 items, 101 prices, total 14904\", \"extra 200: 203 items, 201 prices, total 59754\", \"extra 300: 303 items, 301 prices, total 134604\"]",
                    "totals 36 3729",
                    "cart Cart(items: [5, 6, 7], prices: [\"tea\": 4], factor: 2)",
                ]),
            ("stress-shared-list.agni",
                [
                    "item 1 sum 624765 original 5",
                    "item 2 sum 1124765 original 5",
                    "item 3 sum 1624765 original 5",
                    "item 4 sum 2124765 original 5",
                    "sums [624765, 1124765, 1624765, 2124765, 2624765, 3124765, 3624765, 4124765]",
                    "pair 4624765 4624765",
                    "base [1, 2, 3, 4, 5]",
                ]),
            ("stress-shared-map.agni",
                [
                    "tea has 4 after a push, stock still 3",
                    "cake has 2 after a push, stock still 3",
                    "jam has 1 after a push, stock still 3",
                    "rice has 1 after a push, stock still 3",
                    "sizes [13024, 23044, 33064, 43084, 53104, 63124]",
                    "shelves 4 2 1",
                    "stock [\"tea\": [1, 2, 3], \"cake\": [4], \"jam\": []]",
                ]),
        ];

        string folder = Path.Combine(Repo.Root, "tests", "F31-parallel", "Samples", "stress");
        string[] onDisk = [.. Directory.EnumerateFiles(folder, "*.agni").Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
        Check.SameItems(rows.Select(static row => row.File).Order(StringComparer.Ordinal), onDisk, "the stress samples on disk and the rows of this test");

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.File, token => SameEveryRunAsync(Path.Combine(folder, row.File), row.Lines, token), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task SameEveryRunAsync(string samplePath, string[] expectedLines, CancellationToken cancellationToken)
    {
        string source = (await File.ReadAllTextAsync(samplePath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        string expected = SortedLines(string.Join("\n", expectedLines));
        using CodeGenKit kit = CodeGenKit.Open("f31stress");
        ProgramFiles files = await kit.CompileOrFailAsync(source, Path.GetFileName(samplePath), cancellationToken).ConfigureAwait(false);

        var differences = new List<string>();
        for (int run = 1; run <= RunsPerSample; run++)
        {
            ProcessResult result = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
            string actual = SortedLines(result.Output);
            if (result.ExitCode != 0 || result.Error.Length > 0 || !string.Equals(expected, actual, StringComparison.Ordinal))
            {
                differences.Add(
                    $"run {run} of {RunsPerSample}: exit code {result.ExitCode}\nsorted output:\n{actual}standard error:\n{result.Error}");
            }
        }

        Check.True(
            differences.Count == 0,
            $"{differences.Count} of {RunsPerSample} compiled runs differ from the expected sorted lines:\n{expected}\n" + string.Join("\n", differences));
    }

    private static string SortedLines(string output)
    {
        string[] lines = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Array.Sort(lines, StringComparer.Ordinal);
        return string.Concat(lines.Select(static line => line + "\n"));
    }
}
