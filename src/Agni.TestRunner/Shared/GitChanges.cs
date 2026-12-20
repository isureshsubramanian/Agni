using System.ComponentModel;

namespace Agni.TestRunner;

public static class GitChanges
{
    public static async Task<(IReadOnlyList<string>? Files, string? Problem)> ListAsync(
        string repositoryRoot, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            result = await ProcessRun.RunAsync(
                "git",
                ["status", "--porcelain=v1", "-z", "--untracked-files=all"],
                repositoryRoot,
                environment: null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception)
        {
            return (null, "--changed needs git, and git could not be started.");
        }

        return result.ExitCode == 0
            ? (ParseStatus(result.Output), null)
            : (null, "--changed needs a git repository, and this folder is not one.");
    }

    public static IReadOnlyList<string> ParseStatus(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var files = new List<string>();
        string[] entries = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];
            if (entry.Length < 4)
            {
                continue;
            }

            files.Add(entry[3..]);

            if ((entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') && i + 1 < entries.Length)
            {
                files.Add(entries[++i]);
            }
        }

        return files;
    }
}
