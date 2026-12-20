using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Keepers;

internal static class KeeperStressTests
{
    private const int RunsPerSample = 20;

    private const int SecondsPerRun = 60;

    [Test]
    private static async Task Opposite_order_visits_never_deadlock(CancellationToken cancellationToken)
    {
        (string File, string Expected)[] rows =
        [
            ("keeper-opposite-order.agni",
                "rounds 10000 10000\na 60000 b 40000 sum 100000 visits 20000 20000\n"),
        ];

        string folder = Path.Combine(Repo.Root, "tests", "F30-keepers", "Samples", "stress");
        string[] onDisk = [.. Directory.EnumerateFiles(folder, "*.agni").Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
        Check.SameItems(rows.Select(static row => row.File).Order(StringComparer.Ordinal), onDisk, "the keeper stress samples on disk and the rows of this test");

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.File, token => NeverStuckAsync(Path.Combine(folder, row.File), row.Expected, token), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task NeverStuckAsync(string samplePath, string expected, CancellationToken cancellationToken)
    {
        string source = (await File.ReadAllTextAsync(samplePath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        using CodeGenKit kit = CodeGenKit.Open("f30stress");
        ProgramFiles files = await kit.CompileOrFailAsync(source, Path.GetFileName(samplePath), cancellationToken).ConfigureAwait(false);

        var differences = new List<string>();
        for (int run = 1; run <= RunsPerSample; run++)
        {
            using var perRun = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            perRun.CancelAfter(TimeSpan.FromSeconds(SecondsPerRun));
            ProcessResult result;
            try
            {
                result = await kit.RunAsync(files, perRun.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (perRun.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new CheckFailedException(
                    $"run {run} of {RunsPerSample} did not finish within {SecondsPerRun} seconds and was stopped: the opposite-order visits are stuck (a deadlock)");
            }

            if (result.ExitCode != 0 || result.Error.Length > 0 || !string.Equals(expected, result.Output, StringComparison.Ordinal))
            {
                differences.Add($"run {run} of {RunsPerSample}: exit code {result.ExitCode}\noutput:\n{result.Output}standard error:\n{result.Error}");
            }
        }

        Check.True(
            differences.Count == 0,
            $"{differences.Count} of {RunsPerSample} compiled runs differ from the expected output:\n{expected}" + string.Join("\n", differences));
    }
}
