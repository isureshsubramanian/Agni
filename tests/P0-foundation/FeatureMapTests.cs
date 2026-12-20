using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class FeatureMapTests
{
    private const string Sample = """
        {
          "kernelGroup": "F18-kernel",
          "kernelFolder": "src/Agni.Kernel",
          "proofFeatures": ["F19-proved", "F21-loops"],
          "shared": {
            "src/Agni.Syntax/Shared": ["F01-functions", "F09-records"],
            "src/Agni.Syntax/Agni.Syntax.csproj": ["*"],
            "global.json": ["*"]
          }
        }
        """;

    private static readonly string[] Known = ["F01-functions", "F09-records", "F14-promises", "F18-kernel", "F19-proved", "F21-loops"];

    private static FeatureMap Map()
    {
        (FeatureMap? map, IReadOnlyList<string> problems) = FeatureMap.Parse(Sample);
        Check.True(map is not null, "the sample map should be valid: " + string.Join(" ", problems));
        return map!;
    }

    [Test(Smoke = true)]
    private static async Task Change_in_a_feature_folder_runs_that_group_and_the_kernel(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan fromTests = Map().PlanFor(["tests/F14-promises/Run/Kept.cs"], Known);
        Check.SameItems(["F14-promises", "F18-kernel"], fromTests.FocusedGroups, "focused");
        Check.SameItems([], fromTests.SmokeGroups, "smoke");

        ChangePlan fromSource = Map().PlanFor(["src/Agni.Syntax/F01-functions/Lexer.cs"], Known);
        Check.SameItems(["F01-functions", "F18-kernel"], fromSource.FocusedGroups, "focused");
    }

    [Test]
    private static async Task Change_in_a_shared_folder_runs_the_smoke_sets_of_its_features(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan plan = Map().PlanFor([@"src\Agni.Syntax\Shared\Text.cs"], Known);
        Check.SameItems(["F18-kernel"], plan.FocusedGroups, "focused");
        Check.SameItems(["F01-functions", "F09-records"], plan.SmokeGroups, "smoke");
        Check.SameItems([], plan.UnmappedFiles, "unmapped");
    }

    [Test]
    private static async Task Star_means_every_feature(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan plan = Map().PlanFor(["global.json"], Known);
        Check.SameItems(["F18-kernel"], plan.FocusedGroups, "focused");
        Check.SameItems(["F01-functions", "F09-records", "F14-promises", "F19-proved", "F21-loops"], plan.SmokeGroups, "smoke");
    }

    [Test]
    private static async Task Change_in_the_kernel_runs_the_kernel_and_the_proof_smoke_sets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan plan = Map().PlanFor(["src/Agni.Kernel/Checker.cs"], Known);
        Check.SameItems(["F18-kernel"], plan.FocusedGroups, "focused");
        Check.SameItems(["F19-proved", "F21-loops"], plan.SmokeGroups, "smoke");
    }

    [Test]
    private static async Task No_change_ever_selects_the_full_suite(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan nothing = Map().PlanFor(["reports/notes.md", "CLAUDE.md", ".gitignore"], Known);
        Check.SameItems([], nothing.FocusedGroups, "documents select nothing");
        Check.SameItems([], nothing.SmokeGroups, "documents select nothing");

        ChangePlan everything = Map().PlanFor(["global.json", "src/Agni.Kernel/Checker.cs", "tests/F14-promises/A.cs"], Known);
        Check.SameItems(["F14-promises", "F18-kernel"], everything.FocusedGroups, "only the touched feature and the kernel run in full");
    }

    [Test]
    private static async Task Changed_source_file_missing_from_the_map_is_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ChangePlan plan = Map().PlanFor(["src/Agni.Syntax/Helpers/Odd.cs"], Known);
        Check.SameItems(["src/Agni.Syntax/Helpers/Odd.cs"], plan.UnmappedFiles, "unmapped");

        RunnerOptions options = RunnerOptions.Parse(["--changed"]).Options!;
        Selection selection = TestSelector.Select(options, [], Map(), ["src/Agni.Syntax/Helpers/Odd.cs"]);
        Check.Equal(1, selection.Problems.Count, "problems");
        Check.Contains("does not say which features it affects", selection.Problems[0]);
    }

    [Test]
    private static async Task Source_folder_missing_from_the_map_fails_the_always_run_check(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("map");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tests", "F14-promises"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Agni.Syntax", "F01-functions"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Agni.Syntax", "Shared"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Agni.Syntax", "obj"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Agni.Kernel", "Rules"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "Agni.Syntax", "Agni.Syntax.csproj"), "<Project />", cancellationToken).ConfigureAwait(false);
            Check.SameItems([], Map().FindUnmapped(root), "a complete map");

            Directory.CreateDirectory(Path.Combine(root, "src", "Agni.Syntax", "Helpers"));
            Directory.CreateDirectory(Path.Combine(root, "tests", "misc"));
            Check.SameItems(["src/Agni.Syntax/Helpers", "tests/misc"], Map().FindUnmapped(root), "two folders the map does not know");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test(Smoke = true)]
    private static async Task The_real_feature_map_is_valid_and_complete(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(Path.Combine(Repo.Root, FeatureMap.FileName), cancellationToken).ConfigureAwait(false);
        (FeatureMap? map, IReadOnlyList<string> problems) = FeatureMap.Parse(text);
        Check.True(map is not null, string.Join(" ", problems));
        Check.SameItems([], map!.FindUnmapped(Repo.Root), "unmapped");
    }

    [Test]
    private static async Task Every_wrong_map_is_explained(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] wrong =
        [
            "not json",
            "[]",
            "{}",
            """{"kernelGroup":"kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":[],"shared":{}}""",
            """{"kernelGroup":"F18-kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":["*"],"shared":{}}""",
            """{"kernelGroup":"F18-kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":[],"shared":{"src/X":["everything"]}}""",
            """{"kernelGroup":"F18-kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":[],"shared":{"src\\X":["*"]}}""",
            """{"kernelGroup":"F18-kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":[],"shared":{"src/X":["*"],"src/X/":["*"]}}""",
            """{"kernelGroup":"F18-kernel","kernelFolder":"src/Agni.Kernel","proofFeatures":[],"shared":{"src/X":"*"}}""",
        ];
        foreach (string json in wrong)
        {
            (FeatureMap? map, IReadOnlyList<string> problems) = FeatureMap.Parse(json);
            Check.True(map is null && problems.Count > 0, $"this map should have been refused: {json}");
        }
    }

    [Test]
    private static async Task Git_status_output_is_read(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Output = " M src/Agni.Syntax/Shared/Text.cs\0?? tests/F14-promises/New file.cs\0R  src/New.cs\0src/Old.cs\0D  global.json\0";
        Check.SameItems(
            ["src/Agni.Syntax/Shared/Text.cs", "tests/F14-promises/New file.cs", "src/New.cs", "src/Old.cs", "global.json"],
            GitChanges.ParseStatus(Output));
    }
}
