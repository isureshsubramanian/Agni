using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class RunnerTests
{
    [Test(Smoke = true)]
    private static async Task Planted_failing_test_fails_the_run(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F92").ConfigureAwait(false);
        Check.Equal(TestHost.ExitFailure, run.ExitCode, "exit code");
        Check.Contains("FAIL  F92-beta  BetaTests.Beta_planted_failure", run.Output);
        Check.Contains("planted: expected <5> but was <4>", run.Output);
        Check.Contains("PASS  F92-beta  BetaTests.Beta_passes", run.Output);
    }

    [Test(Smoke = true)]
    private static async Task Focused_run_executes_only_the_named_group(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F91-alpha").ConfigureAwait(false);
        Check.Equal(TestHost.ExitSuccess, run.ExitCode, "exit code");
        Check.Contains("PASS  F91-alpha  AlphaTests.Alpha_smoke_passes", run.Output);
        Check.Contains("PASS  F91-alpha  AlphaTests.Alpha_other_passes", run.Output);
        Check.DoesNotContain("F92-beta", run.Output);
        Check.DoesNotContain("F93-slow", run.Output);
        Check.Contains("Result: 2 passed, 0 failed, 0 cancelled, 2 total", run.Output);
    }

    [Test]
    private static async Task Two_features_can_be_named(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F91", "--feature", "F92").ConfigureAwait(false);
        Check.Equal(TestHost.ExitFailure, run.ExitCode, "exit code");
        Check.Contains("Result: 3 passed, 2 failed, 0 cancelled, 5 total", run.Output);
    }

    [Test]
    private static async Task Smoke_option_runs_only_smoke_tests(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--smoke").ConfigureAwait(false);
        Check.Equal(TestHost.ExitSuccess, run.ExitCode, "exit code");
        Check.Contains("Result: 1 passed, 0 failed, 0 cancelled, 1 total", run.Output);
    }

    [Test]
    private static async Task Wrongly_shaped_test_is_reported_as_failed(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F92").ConfigureAwait(false);
        Check.Contains("FAIL  F92-beta  BetaTests.Beta_wrong_shape", run.Output);
        Check.Contains("static async Task Name(CancellationToken cancellationToken)", run.Output);
    }

    [Test]
    private static async Task Test_over_its_time_limit_is_stopped_and_fails(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F93", "--timeout-seconds", "1").ConfigureAwait(false);
        Check.Equal(TestHost.ExitFailure, run.ExitCode, "exit code");
        Check.Contains("FAIL  F93-slow  SlowTests.Slow_never_finishes", run.Output);
        Check.Contains("went over its time limit of 1 seconds", run.Output);
    }

    [Test]
    private static async Task Unknown_option_is_a_usage_error(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--nonsense").ConfigureAwait(false);
        Check.Equal(TestHost.ExitUsage, run.ExitCode, "exit code");
        Check.Contains("Unknown option '--nonsense'", run.Error);
    }

    [Test]
    private static async Task Unknown_feature_is_a_usage_error(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F77").ConfigureAwait(false);
        Check.Equal(TestHost.ExitUsage, run.ExitCode, "exit code");
        Check.Contains("No test group is called 'F77'", run.Error);
    }

    [Test]
    private static async Task Changed_without_a_feature_map_is_a_usage_error(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--changed").ConfigureAwait(false);
        Check.Equal(TestHost.ExitUsage, run.ExitCode, "exit code");
    }

    [Test]
    private static async Task Json_report_lists_every_test(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F92", "--json").ConfigureAwait(false);
        Check.Equal(TestHost.ExitFailure, run.ExitCode, "exit code");
        using JsonDocument report = JsonDocument.Parse(run.Output);
        JsonElement root = report.RootElement;
        Check.Equal(1, root.GetProperty("passed").GetInt32(), "passed");
        Check.Equal(2, root.GetProperty("failed").GetInt32(), "failed");
        Check.Equal(3, root.GetProperty("total").GetInt32(), "total");
        JsonElement planted = root.GetProperty("tests").EnumerateArray()
            .Single(static t => t.GetProperty("name").GetString() == "BetaTests.Beta_planted_failure");
        Check.Equal("failed", planted.GetProperty("outcome").GetString(), "outcome");
        Check.Equal("F92-beta", planted.GetProperty("group").GetString(), "group");
        Check.Contains("planted", planted.GetProperty("message").GetString() ?? string.Empty);
    }

    [Test]
    private static async Task Help_lists_the_options(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--help").ConfigureAwait(false);
        Check.Equal(TestHost.ExitSuccess, run.ExitCode, "exit code");
        Check.Contains("--feature", run.Output);
        Check.Contains("--changed", run.Output);
    }

    [Test]
    private static async Task Cancelling_a_run_stops_the_test(CancellationToken cancellationToken)
    {
        TestCase slow = TestDiscovery.Discover(typeof(RunnerTests).Assembly)
            .Single(static t => t.Name == "RunnerTests.Cancelling_a_run_stops_the_test") with
        {
            Method = typeof(RunnerTests).GetMethod(nameof(WaitForeverAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(TimeSpan.FromMilliseconds(50));
        TestResult result = await TestExecutor.RunAsync(slow, TimeSpan.FromSeconds(30), stop.Token).ConfigureAwait(false);
        Check.Equal(TestOutcome.Cancelled, result.Outcome, "outcome");
    }

    private static Task WaitForeverAsync(CancellationToken cancellationToken) =>
        Task.Delay(Timeout.Infinite, cancellationToken);
}
