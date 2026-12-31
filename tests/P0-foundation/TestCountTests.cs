using System.Text;
using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class TestCountTests
{
    private const string FoundationGroup = "P0";
    private const int FoundationCap = 60;
    private const int PlannedFeatureTestTotal = 1298;

    private static readonly Dictionary<string, int> PlannedPerFeature = new(StringComparer.Ordinal)
    {
        ["F01"] = 40, ["F02"] = 25, ["F03"] = 15, ["F04"] = 30, ["F05"] = 25, ["F06"] = 20, ["F07"] = 25,
        ["F08"] = 20, ["F09"] = 30, ["F10"] = 30, ["F11"] = 35, ["F12"] = 35, ["F13"] = 30, ["F14"] = 35,
        ["F15"] = 25, ["F16"] = 20, ["F17"] = 25, ["F40"] = 25, ["F43"] = 20, ["F18"] = 60, ["F19"] = 40,
        ["F20"] = 25, ["F21"] = 40, ["F22"] = 30, ["F23"] = 25, ["F42"] = 25, ["F24"] = 35, ["F25"] = 35,
        ["F26"] = 35, ["F38"] = 25, ["F27"] = 35, ["F28"] = 25, ["F29"] = 20, ["F30"] = 30, ["F31"] = 30,
        ["F32"] = 30, ["F33"] = 20, ["F39"] = 25, ["F41"] = 15, ["F34"] = 20, ["F35"] = 20, ["F36"] = 25,
        ["F37"] = 15, ["F46"] = 25, ["F47"] = 40, ["F48"] = 30, ["F51"] = 8,
    };

    [Test(Smoke = true)]
    private static async Task Test_counts_stay_within_the_plan(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Check.Equal(PlannedFeatureTestTotal, PlannedPerFeature.Values.Sum(), "the planned numbers add up to the planned total");

        IReadOnlyList<TestCase> all = TestDiscovery.Discover(typeof(TestCountTests).Assembly);
        var groups = all
            .GroupBy(static t => t.Group, StringComparer.Ordinal)
            .Select(static g => (
                Group: g.Key,
                Id: ShortId(g.Key),
                All: g.Count(),
                FullGate: g.Count(static t => t.FullGate),
                Smoke: g.Count(static t => t.Smoke)))
            .OrderBy(static g => g.Group, StringComparer.Ordinal)
            .ToList();

        var problems = new List<string>();
        int total = 0;
        foreach (var g in groups)
        {
            int? cap = g.Id == FoundationGroup ? FoundationCap : PlannedPerFeature.TryGetValue(g.Id, out int planned) ? planned : null;
            if (cap is null)
            {
                problems.Add($"{g.Group} has no planned number in the guard's table; add the design's figure for it.");
            }
            else if (g.All > cap)
            {
                problems.Add($"{g.Group} {g.All} / {cap}");
            }

            if (g.Id != FoundationGroup)
            {
                total += g.All;
            }
        }

        if (total > PlannedFeatureTestTotal)
        {
            problems.Add($"Features total {total} / {PlannedFeatureTestTotal}");
        }

        if (problems.Count == 0)
        {
            return;
        }

        var message = new StringBuilder();
        message.AppendLine("Test counts grew past the plan (D-440). Every test counts, FullGate tests included. Add new cases as rows in an existing table test.");
        foreach (string problem in problems)
        {
            message.AppendLine("  " + problem);
        }

        message.AppendLine("Current counts (all / FullGate / smoke):");
        foreach (var g in groups)
        {
            message.AppendLine($"  {g.Group}: {g.All} / {g.FullGate} / {g.Smoke}");
        }

        message.Append($"Features total: {total} of {PlannedFeatureTestTotal} ({FoundationGroup} not counted)");
        Check.Fail(message.ToString());
    }

    private static string ShortId(string group)
    {
        int dash = group.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 ? group[..dash] : group;
    }
}
