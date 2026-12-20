namespace Agni.TestRunner;

public sealed record Selection(IReadOnlyList<TestCase> Tests, IReadOnlyList<string> Problems, int FullGateLeftOut = 0);

public static class TestSelector
{
    public const string DefaultKernelGroup = "F18-kernel";

    public static Selection Select(
        RunnerOptions options,
        IReadOnlyList<TestCase> all,
        FeatureMap? map,
        IReadOnlyList<string>? changedFiles)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(all);
        string kernelGroup = map?.KernelGroup ?? DefaultKernelGroup;
        string[] knownGroups = [.. all.Select(static t => t.Group).Distinct(StringComparer.Ordinal)];
        var problems = new List<string>();
        IEnumerable<TestCase> chosen;
        var gateGroups = new HashSet<string>(StringComparer.Ordinal);

        if (options.Changed)
        {
            if (map is null || changedFiles is null)
            {
                return new Selection([], ["--changed needs the feature map and the list of changed files."]);
            }

            ChangePlan plan = map.PlanFor(changedFiles, knownGroups);
            foreach (string file in plan.UnmappedFiles)
            {
                problems.Add($"'{file}' changed, but {FeatureMap.FileName} does not say which features it affects. Add it to the map.");
            }

            chosen = all.Where(t => plan.FocusedGroups.Contains(t.Group) || (t.Smoke && plan.SmokeGroups.Contains(t.Group)));
            gateGroups.UnionWith(plan.ChangedGroups ?? plan.FocusedGroups);
        }
        else if (options.Features.Count > 0)
        {
            var groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (string selector in options.Features)
            {
                string[] matches = [.. knownGroups.Where(g => GroupId.Matches(g, selector))];
                if (matches.Length == 0)
                {
                    problems.Add($"No test group is called '{selector}'. The groups are: {string.Join(", ", knownGroups)}.");
                }

                groups.UnionWith(matches);
            }

            gateGroups.UnionWith(groups);

            groups.Add(kernelGroup);
            chosen = all.Where(t => groups.Contains(t.Group));
        }
        else
        {
            chosen = all;
        }

        if (options.Smoke)
        {
            chosen = chosen.Where(static t => t.Smoke);
        }

        TestCase[] picked = [.. chosen];
        int leftOut = 0;
        if (!IsFullRun(options))
        {
            bool Kept(TestCase t) => !t.FullGate || (options.FullGate && !options.Smoke && gateGroups.Contains(t.Group));
            leftOut = picked.Count(t => !Kept(t));
            picked = [.. picked.Where(Kept)];
        }

        return problems.Count > 0 ? new Selection([], problems) : new Selection(picked, problems, leftOut);
    }

    public static bool IsFullRun(RunnerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !options.Changed && !options.Smoke && options.Features.Count == 0;
    }
}
