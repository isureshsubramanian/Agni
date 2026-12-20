using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class FullGateTests
{
    [Test(Smoke = true)]
    private static async Task Full_run_includes_full_gate_tests(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--timeout-seconds", "1").ConfigureAwait(false);
        Check.Contains("PASS  F94-gate  GateTests.Gate_full_run_only", run.Output);
        Check.Contains("FAIL  F94-gate  GateTests.Gate_smoke_and_full", run.Output);
        Check.Contains("cannot be both Smoke and FullGate", run.Output);
        Check.Contains("SKIP  F94-gate  GateTests.Gate_skipped", run.Output);
        Check.Contains("planted skip", run.Output);
        Check.DoesNotContain("Left out", run.Output);
    }

    [Test(Smoke = true)]
    private static async Task Focused_run_leaves_out_full_gate_tests(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F94").ConfigureAwait(false);
        Check.Equal(TestHost.ExitSuccess, run.ExitCode, "exit code: a skipped test does not fail the run");
        Check.DoesNotContain("Gate_full_run_only", run.Output);
        Check.DoesNotContain("Gate_smoke_and_full", run.Output);
        Check.Contains("SKIP  F94-gate  GateTests.Gate_skipped", run.Output);
        Check.Contains("Left out 2 full-run-only tests (FullGate)", run.Output);
        Check.Contains("Result: 0 passed, 0 failed, 0 cancelled, 1 skipped, 1 total", run.Output);
    }

    [Test]
    private static async Task Smoke_run_leaves_out_full_gate_tests(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--smoke").ConfigureAwait(false);
        Check.DoesNotContain("Gate_smoke_and_full", run.Output);
        Check.Contains("Left out 1 full-run-only tests (FullGate)", run.Output);
    }

    [Test]
    private static async Task Json_report_counts_skipped_tests(CancellationToken cancellationToken)
    {
        ProcessResult run = await Repo.RunPlantedAsync(cancellationToken, "--feature", "F94", "--json").ConfigureAwait(false);
        using JsonDocument report = JsonDocument.Parse(run.Output);
        Check.Equal(1, report.RootElement.GetProperty("skipped").GetInt32(), "skipped");
        JsonElement skipped = report.RootElement.GetProperty("tests").EnumerateArray().Single();
        Check.Equal("skipped", skipped.GetProperty("outcome").GetString(), "outcome");
    }

    [Test]
    private static async Task Changed_run_leaves_out_full_gate_tests(CancellationToken cancellationToken)
    {
        string mapText = await File.ReadAllTextAsync(Path.Combine(Repo.Root, FeatureMap.FileName), cancellationToken).ConfigureAwait(false);
        (FeatureMap? map, _) = FeatureMap.Parse(mapText);
        Check.True(map is not null, "the repository's feature map should be valid");
        TestCase[] all = Cases();
        (RunnerOptions? changed, _) = RunnerOptions.Parse(["--changed"]);
        Selection selection = TestSelector.Select(changed!, all, map, ["src/Agni.Kernel/F18-kernel/Checker.cs"]);
        Check.SameItems(["Ordinary"], selection.Tests.Select(static t => t.Name), "tests chosen for a kernel change");
        Check.Equal(1, selection.FullGateLeftOut, "left out");
        (RunnerOptions? gated, _) = RunnerOptions.Parse(["--changed", "--full-gate"]);
        Selection withGate = TestSelector.Select(gated!, all, map, ["src/Agni.Kernel/F18-kernel/Checker.cs"]);
        Check.SameItems(["Gate", "Ordinary"], withGate.Tests.Select(static t => t.Name), "--changed --full-gate also runs the changed groups' FullGate tests");
        Check.Equal(0, withGate.FullGateLeftOut, "left out with --full-gate");
        Selection elsewhere = TestSelector.Select(gated!, all, map, ["tests/F35-libraries/LibraryPackTests.cs"]);
        Check.SameItems(["Ordinary"], elsewhere.Tests.Select(static t => t.Name), "--changed --full-gate adds no FullGate tests of the kernel group it adds on its own, as --feature does");
        Check.Equal(1, elsewhere.FullGateLeftOut, "the kernel group's FullGate test stays out");
    }

    [Test]
    private static async Task Only_a_run_with_no_options_is_a_full_run(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[][] partial = [["--feature", "F18"], ["--smoke"], ["--changed"], ["--feature", "F18", "--smoke"]];
        foreach (string[] args in partial)
        {
            (RunnerOptions? options, _) = RunnerOptions.Parse(args);
            Check.True(!TestSelector.IsFullRun(options!), string.Join(' ', args) + " is not a full run");
        }

        (RunnerOptions? full, _) = RunnerOptions.Parse(["--json", "--timeout-seconds", "5"]);
        Check.True(TestSelector.IsFullRun(full!), "a run with no selection options is a full run");
        Selection selection = TestSelector.Select(full!, Cases(), map: null, changedFiles: null);
        Check.SameItems(["Gate", "Ordinary"], selection.Tests.Select(static t => t.Name), "a full run");
        Check.Equal(0, selection.FullGateLeftOut, "left out");

        (RunnerOptions? gated, _) = RunnerOptions.Parse(["--feature", "F18", "--full-gate"]);
        Check.True(!TestSelector.IsFullRun(gated!), "--feature with --full-gate is still not a full run");
        Selection withGate = TestSelector.Select(gated!, Cases(), map: null, changedFiles: null);
        Check.SameItems(["Gate", "Ordinary"], withGate.Tests.Select(static t => t.Name), "--feature F18 --full-gate");
        Check.Equal(0, withGate.FullGateLeftOut, "left out with --full-gate");

        TestCase[] otherGroup = [.. Cases().Select(static t => t with { Group = "F25-float-text" })];
        Selection kernelOnlyAdded = TestSelector.Select(gated!, [.. Cases(), .. otherGroup], map: null, changedFiles: null);
        Check.SameItems(["Gate", "Ordinary"], kernelOnlyAdded.Tests.Where(static t => t.Group == "F18-kernel").Select(static t => t.Name), "the asked-for group");

        (RunnerOptions? other, _) = RunnerOptions.Parse(["--feature", "F25", "--full-gate"]);
        Selection kernelAdded = TestSelector.Select(other!, [.. Cases(), .. otherGroup], map: null, changedFiles: null);
        Check.SameItems(["F18-kernel/Ordinary", "F25-float-text/Gate", "F25-float-text/Ordinary"], kernelAdded.Tests.Select(static t => t.Group + "/" + t.Name), "--full-gate adds FullGate tests only for the groups asked for, not the kernel group added on its own");
        Check.Equal(1, kernelAdded.FullGateLeftOut, "the kernel group's FullGate test stays out");
    }

    private static TestCase[] Cases()
    {
        System.Reflection.MethodInfo method = typeof(FullGateTests).GetMethod(
            nameof(Only_a_run_with_no_options_is_a_full_run),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return
        [
            new TestCase("F18-kernel", "Gate", Smoke: false, method, Problem: null, FullGate: true),
            new TestCase("F18-kernel", "Ordinary", Smoke: false, method, Problem: null),
        ];
    }
}
