using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal sealed class CliKit : IDisposable
{
    private CliKit(string folder)
    {
        Folder = folder;
    }

    public static readonly IReadOnlyDictionary<string, string?> NoModelEnvironment =
        new Dictionary<string, string?>(StringComparer.Ordinal) { ["AGNI_MODEL_A"] = string.Empty, ["AGNI_MODEL_B"] = string.Empty };

    public string Folder { get; }

    public IReadOnlyDictionary<string, string?> Environment =>
        new Dictionary<string, string?>(NoModelEnvironment, StringComparer.Ordinal)
        {
            ["AGNI_NUGET_CONFIG"] = Directory.EnumerateFiles(Folder, "nuget.config", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault(),
        };

    public static CliKit Open(string testName) => new(Repo.NewTempFolder("cli-" + testName));

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F02-tooling", "Samples", name);

    public async Task<string> CopySampleAsync(string sampleName, CancellationToken cancellationToken)
    {
        string target = Path.Combine(Folder, sampleName);
        byte[] bytes = await File.ReadAllBytesAsync(SamplePath(sampleName), cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(target, bytes, cancellationToken).ConfigureAwait(false);
        return target;
    }

    public async Task<string> WriteAsync(string fileName, string text, CancellationToken cancellationToken)
    {
        string target = Path.Combine(Folder, fileName);
        if (fileName.EndsWith(".baseline.json", StringComparison.Ordinal) && text.Contains("approvalFingerprint", StringComparison.Ordinal)
            && global::Agni.Lock.ApprovalSeal.Fits(System.Text.Json.JsonElement.Parse(text)) == false)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, "\"approvalFingerprint\"\\s*:\\s*\"[^\"]*\"\\s*,\\s*", string.Empty);
        }

        await File.WriteAllTextAsync(target, text, cancellationToken).ConfigureAwait(false);
        return target;
    }

    public string[] FileNames() =>
        [.. Directory.EnumerateFileSystemEntries(Folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    public async Task<ProcessResult> AgniAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Agni.Program, .. arguments], Folder, Environment, cancellationToken)
            .ConfigureAwait(false);
        return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
    }

    private static readonly string ExpectMarker = new string('/', 2) + " expect: ";

    public static List<string> ExpectedLines(string sampleText) =>
        [.. sampleText.ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.StartsWith(ExpectMarker, StringComparison.Ordinal))
            .Select(line => line[ExpectMarker.Length..])];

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
