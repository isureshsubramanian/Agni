using Agni.Metadata;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class ReferenceFolderTests
{
    [Test]
    private static Task Reference_folder_lookup_checks_target_and_root(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("installed target", Installed_target_gives_the_folder_with_the_base_library),
                ("invalid or unavailable target", Unavailable_or_malformed_targets_are_refused),
                ("missing folder and blank target", Missing_dotnet_folder_and_empty_target_are_both_reported),
            ],
            cancellationToken);

    private static Task Installed_target_gives_the_folder_with_the_base_library(CancellationToken cancellationToken)
    {
        ReferenceFolderResult result = ReferenceFolders.Locate(ReferencePack.DotnetRoot, ReferencePack.Target);
        Check.True(result.Found, result.Problem ?? "no folder");
        Check.Equal(ReferencePack.Target, Path.GetFileName(result.Folder));
        Check.True(File.Exists(Path.Combine(result.Folder!, "System.Runtime.dll")), "System.Runtime.dll should be in the folder");
        return Task.CompletedTask;
    }

    private static Task Unavailable_or_malformed_targets_are_refused(CancellationToken cancellationToken)
    {
        (string Target, string Problem, string? AvailableTarget)[] rows =
        [
            ("net99.0", "No reference libraries for net99.0 were found", ReferencePack.Target),
            ("net11", "'net11' is not a target name", null),
            ("netcoreapp3.1", "'netcoreapp3.1' is not a target name", null),
            ("net4.8", "'net4.8' is not a target name", null),
            ("NET11.0", "'NET11.0' is not a target name", null),
            ("net11.0x", "'net11.0x' is not a target name", null),
            ("net.0", "'net.0' is not a target name", null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReferenceFolderResult result = ReferenceFolders.Locate(ReferencePack.DotnetRoot, row.Target);
            Check.True(!result.Found, $"'{row.Target}' should be refused");
            Check.True(result.Problem?.Contains(row.Problem, StringComparison.Ordinal) == true, $"{row.Target}: {result.Problem}");
            if (row.AvailableTarget is string available)
            {
                Check.True(result.Problem?.Contains(available, StringComparison.Ordinal) == true, $"{row.Target}: expected available target {available} in {result.Problem}");
            }
        }

        Check.Equal((12, 0), ReferenceFolders.ParseTarget("net12.0"), "net12.0 parses as a valid target");
        return Task.CompletedTask;
    }

    private static Task Missing_dotnet_folder_and_empty_target_are_both_reported(CancellationToken cancellationToken)
    {
        string missing = Path.Combine(Path.GetTempPath(), "agni-no-such-dotnet-" + Guid.NewGuid().ToString("N"));
        IReadOnlyList<string> problems = ReferenceFolders.CheckInputs(missing, " ");
        Check.Equal(2, problems.Count, "problems");
        Check.Contains("does not exist", problems[0]);
        Check.Contains("The target was not given", problems[1]);
        return Task.CompletedTask;
    }
}
