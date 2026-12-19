using Agni.Metadata;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class ReferenceFolderTests
{
    [Test]
    private static Task Installed_target_gives_the_folder_with_the_base_library(CancellationToken cancellationToken)
    {
        ReferenceFolderResult result = ReferenceFolders.Locate(ReferencePack.DotnetRoot, ReferencePack.Target);
        Check.True(result.Found, result.Problem ?? "no folder");
        Check.Equal(ReferencePack.Target, Path.GetFileName(result.Folder));
        Check.True(File.Exists(Path.Combine(result.Folder!, "System.Runtime.dll")), "System.Runtime.dll should be in the folder");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Unknown_target_version_is_a_plain_words_problem(CancellationToken cancellationToken)
    {
        ReferenceFolderResult result = ReferenceFolders.Locate(ReferencePack.DotnetRoot, "net99.0");
        Check.True(!result.Found, "net99.0 should not be found");
        Check.Contains("No reference libraries for net99.0 were found", result.Problem!);
        Check.Contains(ReferencePack.Target, result.Problem!);
        Check.Equal((12, 0), ReferenceFolders.ParseTarget("net12.0"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Malformed_target_names_are_refused(CancellationToken cancellationToken)
    {
        foreach (string target in new[] { "net11", "netcoreapp3.1", "net4.8", "NET11.0", "net11.0x", "net.0" })
        {
            ReferenceFolderResult result = ReferenceFolders.Locate(ReferencePack.DotnetRoot, target);
            Check.True(!result.Found, $"'{target}' should be refused");
            Check.Contains($"'{target}' is not a target name", result.Problem!);
        }

        return Task.CompletedTask;
    }

    [Test]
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
