using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class OptionsAndGroupTests
{
    [Test]
    private static async Task Options_are_read(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (RunnerOptions? options, IReadOnlyList<string> problems) =
            RunnerOptions.Parse(["--feature", "F14", "--feature", "F18-kernel", "--json", "--smoke", "--timeout-seconds", "5"]);
        Check.Equal(0, problems.Count, "problems");
        Check.True(options is not null, "options were expected");
        Check.SameItems(["F14", "F18-kernel"], options!.Features);
        Check.True(options.Json && options.Smoke && !options.Changed && !options.Help, "flags");
        Check.Equal(TimeSpan.FromSeconds(5), options.Timeout, "timeout");
        Check.True(!options.FullGate, "--full-gate is off unless asked for");

        (RunnerOptions? gated, IReadOnlyList<string> gatedProblems) = RunnerOptions.Parse(["--feature", "F25", "--full-gate"]);
        Check.Equal(0, gatedProblems.Count, "--feature with --full-gate problems");
        Check.True(gated is { FullGate: true }, "--full-gate is read");

        System.Reflection.MethodInfo method = typeof(OptionsAndGroupTests).GetMethod(
            nameof(Options_are_read), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var plain = new TestCase("F25-float-text", "Plain", Smoke: false, method, Problem: null);
        var longer = new TestCase("F25-float-text", "Longer", Smoke: false, method, Problem: null, Timeout: TimeSpan.FromMinutes(10));
        Check.Equal(TimeSpan.FromSeconds(5), TestHost.TimeLimit(plain, options), "a test without its own limit gets the runner's limit");
        Check.Equal(TimeSpan.FromMinutes(10), TestHost.TimeLimit(longer, options), "a test's own longer limit wins");
        (RunnerOptions? generous, _) = RunnerOptions.Parse(["--timeout-seconds", "900"]);
        Check.Equal(TimeSpan.FromSeconds(900), TestHost.TimeLimit(longer, generous!), "a longer runner limit is never cut by the test's own limit");
        TestCase[] ownLimits = [.. TestDiscovery.Discover(typeof(OptionsAndGroupTests).Assembly).Where(static t => t.Timeout is not null)];
        const string FloatTest = "FloatAgreementTests.Binary64_agrees_on_one_million_seeded_samples_per_operation";
        Check.SameItems(
            [
                "VerifyOptionsTests.Verify_all_proved_cases",
                "BoundedSampleTests.A_path_within_the_bound_that_cannot_be_proved_is_never_Bounded",
                FloatTest,
                "TwinTests.Verify_twins",
                "PackageTests.Packages_are_restored_locked_and_used",
                "SdkBuildTests.Dotnet_build_uses_the_Agni_SDK",
                "LibraryCallerTests.Audit_and_approval_track_library_promises",
                "LibraryCallerTests.Callers_are_checked_against_the_packaged_contract",
                "LibraryPackTests.Pack_writes_what_the_package_holds",
            ],
            ownLimits.Select(static t => t.Name),
            "only the tests the owner granted a longer limit set their own limit");
        Check.Equal(TimeSpan.FromMinutes(10), ownLimits.Single(static t => t.Name == FloatTest).Timeout, "the one-million float test has its own 10-minute limit");
        foreach (TestCase slow in ownLimits.Where(static t => t.Name != FloatTest))
        {
            Check.True(slow.Timeout <= TimeSpan.FromSeconds(240), slow.Name + " sets at most 240 seconds");
        }
    }

    [Test]
    private static async Task No_options_means_run_everything(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (RunnerOptions? options, _) = RunnerOptions.Parse([]);
        Check.True(options is { Features.Count: 0, Changed: false, Smoke: false, Json: false }, "defaults");
        Check.Equal(RunnerOptions.DefaultTimeout, options!.Timeout, "timeout");
    }

    [Test]
    private static async Task Every_wrong_command_line_is_explained(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[][] wrong =
        [
            ["--feature"],
            ["--feature", "--json"],
            ["--timeout-seconds"],
            ["--timeout-seconds", "0"],
            ["--timeout-seconds", "soon"],
            ["--timeout-seconds", "-3"],
            ["--changed", "--feature", "F14"],
            ["F14"],
            ["--full-gate"],
            ["--full-gate", "--json"],
            ["--feature", "F14", "--full-gate", "--smoke"],
        ];
        foreach (string[] args in wrong)
        {
            (RunnerOptions? options, IReadOnlyList<string> problems) = RunnerOptions.Parse(args);
            Check.True(options is null && problems.Count > 0, $"'{string.Join(' ', args)}' should have been refused");
        }
    }

    [Test]
    private static async Task Group_names_are_recognised(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string good in (string[])["F14-promises", "P0-foundation", "F06-runtime-checks", "F1-a"])
        {
            Check.True(GroupId.IsValid(good), $"'{good}' is a group name");
        }

        foreach (string bad in (string[])["", "F14", "F14-", "F-promises", "F123-promises", "f14-promises", "F14-Promises", "F14--x", "F14-x-", "X14-promises", "Shared"])
        {
            Check.True(!GroupId.IsValid(bad), $"'{bad}' is not a group name");
        }
    }

    [Test]
    private static async Task Group_comes_from_the_nearest_feature_folder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("F14-promises", GroupId.FromPath("/repo/tests/F14-promises/Run/KeptTests.cs"), "unix path");
        Check.Equal("F14-promises", GroupId.FromPath(@"C:\repo\tests\F14-promises\KeptTests.cs"), "windows path");
        Check.Equal("F92-beta", GroupId.FromPath("/repo/tests/P0-foundation/_fixtures/F92-beta/BetaTests.cs"), "nearest wins");
        Check.Equal<string?>(null, GroupId.FromPath("/repo/tests/Program.cs"), "no feature folder");
        Check.Equal<string?>(null, GroupId.FromPath("/repo/tests/F14-promises"), "the file name itself does not count");
    }

    [Test]
    private static async Task Group_is_selected_by_short_or_full_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.True(GroupId.Matches("F14-promises", "F14"), "short id");
        Check.True(GroupId.Matches("F14-promises", "f14-PROMISES"), "full name, any case");
        Check.True(!GroupId.Matches("F14-promises", "F1"), "a prefix of the id is not a match");
        Check.True(!GroupId.Matches("F14-promises", "F15"), "another id");
    }

    [Test]
    private static async Task Every_test_here_is_in_the_foundation_group(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<TestCase> tests = TestDiscovery.Discover(typeof(OptionsAndGroupTests).Assembly);
        Check.True(tests.Count > 20, "the tests were discovered");
        foreach (TestCase test in tests)
        {
            Check.True(test.Problem is null, $"{test.Name}: {test.Problem}");
            Check.True(GroupId.IsValid(test.Group), $"{test.Name} is in group {test.Group}");
        }
    }
}
