using System.Diagnostics;
using System.Reflection;

namespace Agni.TestRunner;

public sealed record TestHostSettings(Assembly Assembly, string? RepositoryRoot, TextWriter Output, TextWriter Error);

public static class TestHost
{
    public const int ExitSuccess = 0;
    public const int ExitFailure = 1;
    public const int ExitUsage = 2;

    public const string MapCheckName = "feature-map-is-complete";

    public static async Task<int> RunFromMainAsync(IReadOnlyList<string> args, Assembly assembly, string? repositoryRoot)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            var settings = new TestHostSettings(assembly, repositoryRoot, Console.Out, Console.Error);
            return await RunAsync(args, settings, stop.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TestHostSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        (RunnerOptions? options, IReadOnlyList<string> problems) = RunnerOptions.Parse(args);
        if (options is null)
        {
            return await UsageAsync(settings, problems, cancellationToken).ConfigureAwait(false);
        }

        if (options.Help)
        {
            await settings.Output.WriteLineAsync(RunnerOptions.HelpText.AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitSuccess;
        }

        FeatureMap? map = null;
        if (settings.RepositoryRoot is not null)
        {
            string mapText = await File.ReadAllTextAsync(
                Path.Combine(settings.RepositoryRoot, FeatureMap.FileName), cancellationToken).ConfigureAwait(false);
            (map, problems) = FeatureMap.Parse(mapText);
            if (map is null)
            {
                return await UsageAsync(settings, problems, cancellationToken).ConfigureAwait(false);
            }
        }

        IReadOnlyList<string>? changedFiles = null;
        if (options.Changed)
        {
            if (settings.RepositoryRoot is null)
            {
                return await UsageAsync(settings, ["--changed needs a repository with a feature map."], cancellationToken).ConfigureAwait(false);
            }

            (changedFiles, string? problem) = await GitChanges.ListAsync(settings.RepositoryRoot, cancellationToken).ConfigureAwait(false);
            if (changedFiles is null)
            {
                return await UsageAsync(settings, [problem ?? "The changed files could not be listed."], cancellationToken).ConfigureAwait(false);
            }
        }

        IReadOnlyList<TestCase> all = TestDiscovery.Discover(settings.Assembly);
        Selection selection = TestSelector.Select(options, all, map, changedFiles);
        if (selection.Problems.Count > 0)
        {
            return await UsageAsync(settings, selection.Problems, cancellationToken).ConfigureAwait(false);
        }

        var watch = Stopwatch.StartNew();
        var results = new List<TestResult>();

        async Task RecordAsync(TestResult result)
        {
            results.Add(result);
            if (!options.Json)
            {
                await settings.Output.WriteLineAsync(Report.Line(result).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        if (map is not null && settings.RepositoryRoot is not null)
        {
            await RecordAsync(CheckMap(map, settings.RepositoryRoot)).ConfigureAwait(false);
        }

        foreach (TestCase test in selection.Tests)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            await RecordAsync(await TestExecutor.RunAsync(test, TimeLimit(test, options), cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        }

        if (selection.FullGateLeftOut > 0 && !options.Json)
        {
            string count = selection.FullGateLeftOut.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string note = options.FullGate
                ? "Left out " + count + " full-run-only tests (FullGate) of groups that were not asked for; name a group with --feature to include its FullGate tests."
                : "Left out " + count + " full-run-only tests (FullGate); they run only in a full run with no options, or with --full-gate.";
            await settings.Output.WriteLineAsync(note.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        string closing = options.Json ? Report.Json(results, watch.Elapsed) : Report.Summary(results, watch.Elapsed);
        await settings.Output.WriteLineAsync(closing.AsMemory(), CancellationToken.None).ConfigureAwait(false);

        bool allPassed = !cancellationToken.IsCancellationRequested
            && results.TrueForAll(static r => r.Outcome is TestOutcome.Passed or TestOutcome.Skipped);
        return allPassed ? ExitSuccess : ExitFailure;
    }

    public static TimeSpan TimeLimit(TestCase test, RunnerOptions options)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(options);
        return test.Timeout is { } own && own > options.Timeout ? own : options.Timeout;
    }

    private static TestResult CheckMap(FeatureMap map, string repositoryRoot)
    {
        var watch = Stopwatch.StartNew();
        IReadOnlyList<string> unmapped = map.FindUnmapped(repositoryRoot);
        return unmapped.Count == 0
            ? new TestResult("(always)", MapCheckName, TestOutcome.Passed, watch.Elapsed, null)
            : new TestResult(
                "(always)",
                MapCheckName,
                TestOutcome.Failed,
                watch.Elapsed,
                $"{FeatureMap.FileName} does not cover: {string.Join(", ", unmapped)}. Add each one under \"shared\", or move it into a feature folder.");
    }

    private static async Task<int> UsageAsync(TestHostSettings settings, IReadOnlyList<string> problems, CancellationToken cancellationToken)
    {
        foreach (string problem in problems)
        {
            await settings.Error.WriteLineAsync(problem.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitUsage;
    }
}
