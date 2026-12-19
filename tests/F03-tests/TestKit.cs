using System.Text.RegularExpressions;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.InLanguageTests;

internal sealed partial class TestKit : IDisposable
{
    private TestKit(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }

    public static TestKit Open(string testName) => new(Repo.NewTempFolder("agni-test-" + testName));

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F03-tests", "Samples", name);

    public static string AgniProgram
    {
        get
        {
            string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string configuration = Path.GetFileName(here);
            string bin = Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;
            return Path.Combine(bin, "Agni.Cli", configuration, "agni.dll");
        }
    }

    public async Task<string> CopySampleAsync(string sampleName, CancellationToken cancellationToken)
    {
        string target = Path.Combine(Folder, sampleName);
        byte[] bytes = await File.ReadAllBytesAsync(SamplePath(sampleName), cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(target, bytes, cancellationToken).ConfigureAwait(false);
        return target;
    }

    public string[] FileNames() =>
        [.. Directory.EnumerateFileSystemEntries(Folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    public Task<ProcessResult> AgniAsync(CancellationToken cancellationToken, params string[] arguments) =>
        AgniWithAsync(null, cancellationToken, arguments);

    public async Task<ProcessResult> AgniWithAsync(
        IReadOnlyDictionary<string, string?>? environment, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [AgniProgram, .. arguments], Folder, environment, cancellationToken)
            .ConfigureAwait(false);
        return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
    }

    public static string WithoutTimes(string report) => Seconds().Replace(Times().Replace(report, "(# ms)"), "in # s");

    [GeneratedRegex(@"\(\d+ ms\)")]
    private static partial Regex Times();

    [GeneratedRegex(@"in \d+\.\d s")]
    private static partial Regex Seconds();

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
    }
}
