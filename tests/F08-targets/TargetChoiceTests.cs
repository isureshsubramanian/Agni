using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Targets;

internal static class TargetChoiceTests
{
    private static string OneProblem(Outcome<TargetProfile> outcome)
    {
        Check.True(!outcome.Succeeded, "the target should have been rejected");
        Check.Equal(1, outcome.Problems.Count, "number of problems");
        return outcome.Problems[0];
    }

    [Test(Smoke = true)]
    private static Task Net11_is_accepted_and_gives_its_profile(CancellationToken cancellationToken)
    {
        Outcome<TargetProfile> outcome = TargetChoice.Choose("net11.0");
        Check.True(outcome.Succeeded, "net11.0 should be accepted");
        Check.Equal("net11.0", outcome.Value.Moniker, "moniker");
        Check.Equal(11, outcome.Value.Major, "major version");
        Check.Equal("Microsoft.NETCore.App", outcome.Value.FrameworkName, "framework name");
        Check.Equal("11.0.0", outcome.Value.FrameworkMinimumVersion, "framework minimum version");
        Check.Equal(0, outcome.Problems.Count, "problems");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Surrounding_spaces_and_capital_letters_are_tolerated(CancellationToken cancellationToken)
    {
        Check.Equal("net11.0", TargetChoice.Choose("  NET11.0 ").Value.Moniker, "moniker");
        return Task.CompletedTask;
    }

    [Test]
    private static Task The_default_target_is_net11(CancellationToken cancellationToken)
    {
        Check.Equal("net11.0", TargetProfiles.Default.Moniker, "default target");
        Check.Equal(1, TargetProfiles.All.Count, "supported targets today");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Older_target_is_rejected_with_the_minimum(CancellationToken cancellationToken)
    {
        string problem = OneProblem(TargetChoice.Choose("net8.0"));
        Check.Equal("Agni supports net11.0. 'net8.0' is older than the minimum .NET 11.", problem, "message");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Newer_target_is_rejected_until_it_is_released(CancellationToken cancellationToken)
    {
        string problem = OneProblem(TargetChoice.Choose("net12.0"));
        Check.Equal("net12.0 is not supported yet; it is added when .NET 12 is released.", problem, "message");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Malformed_targets_are_rejected_with_an_example(CancellationToken cancellationToken)
    {
        foreach (string text in new[] { "banana", "net", "net.0", "net11", "net11.1", "net-1.0", "netcoreapp3.1", "net011.0", "net11.0.0" })
        {
            Check.Equal(
                "'" + text + "' is not a .NET target. Write it like net11.0.",
                OneProblem(TargetChoice.Choose(text)),
                "message for " + text);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Empty_or_missing_target_is_rejected(CancellationToken cancellationToken)
    {
        Check.Equal("The target is empty. Write it like net11.0.", OneProblem(TargetChoice.Choose("")), "message for empty");
        Check.Equal("The target is empty. Write it like net11.0.", OneProblem(TargetChoice.Choose(null)), "message for missing");
        return Task.CompletedTask;
    }

    [Test]
    private static Task A_huge_number_is_malformed_not_a_crash(CancellationToken cancellationToken)
    {
        string problem = OneProblem(TargetChoice.Choose("net99999999999999999999.0"));
        Check.Contains("is not a .NET target", problem);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Adding_a_second_profile_is_one_small_addition(CancellationToken cancellationToken)
    {
        TargetProfile net12 = new("net12.0", 12, [Capabilities.RuntimeAsync]);
        TargetProfile[] both = [.. TargetProfiles.All, net12];

        Check.Equal("net12.0", TargetChoice.Choose("net12.0", both).Value.Moniker, "net12.0 once added");
        Check.Equal("Agni supports net11.0, net12.0. 'net8.0' is older than the minimum .NET 11.", OneProblem(TargetChoice.Choose("net8.0", both)), "older message");
        Check.Equal("net13.0 is not supported yet; it is added when .NET 13 is released.", OneProblem(TargetChoice.Choose("net13.0", both)), "newer message");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Net11_provides_runtime_async(CancellationToken cancellationToken)
    {
        TargetProfile net11 = TargetProfiles.Default;
        Check.True(net11.Provides(Capabilities.RuntimeAsync), "net11.0 provides runtime-async");
        Check.Equal(0, TargetChoice.CheckCapability("runtime-async", net11).Count, "problems");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Feature_needing_a_newer_version_names_that_version(CancellationToken cancellationToken)
    {
        TargetProfile net12 = new("net12.0", 12, [Capabilities.RuntimeAsync, "future-thing"]);
        TargetProfile[] both = [.. TargetProfiles.All, net12];

        IReadOnlyList<string> problems = TargetChoice.CheckCapability("future-thing", TargetProfiles.Default, both);
        Check.Equal(1, problems.Count, "number of problems");
        Check.Equal("'future-thing' needs net12.0 or newer, but the target is net11.0. Set the target to net12.0 or newer.", problems[0], "message");
        Check.Equal(0, TargetChoice.CheckCapability("future-thing", net12, both).Count, "problems on net12.0");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Capability_no_version_provides_is_reported(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> problems = TargetChoice.CheckCapability("magic", TargetProfiles.Default);
        Check.SameItems(["No supported .NET version provides 'magic'."], problems, "problems");
        return Task.CompletedTask;
    }
}
