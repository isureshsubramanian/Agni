using System.Globalization;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Foundation;

namespace Agni.Tests.Parallel;

internal static class SequentialSamplesTests
{
    private const string BaselineFileName = "sample-diagnostics-before.txt";
    private const string Separator = " => ";
    private const int FirstThreadCode = 3400;
    private const int LastThreadCode = 3439;

    [Test]
    private static async Task Every_existing_sample_checks_without_thread_errors(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        string testsRoot = Path.Combine(Repo.Root, "tests");
        Dictionary<string, string> before = await ReadBaselineAsync(testsRoot, cancellationToken).ConfigureAwait(false);
        string[] samples = SamplePaths(testsRoot);
        Check.True(samples.Length > 0, "no sample files were found in the Samples folders of the test groups");

        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string samplePath in samples)
        {
            string relative = Path.GetRelativePath(testsRoot, samplePath).Replace('\\', '/');
            seen.Add(relative);
            try
            {
                await TestRows.RunAsync(
                    relative,
                    token => CheckSampleAsync(samplePath, references, before.GetValueOrDefault(relative, string.Empty), token),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                problems.Add(failure.Message);
            }
        }

        foreach (string missing in before.Keys.Where(key => !seen.Contains(key)).Order(StringComparer.Ordinal))
        {
            problems.Add($"{missing}: listed in {BaselineFileName} but the sample file no longer exists");
        }

        Check.True(problems.Count == 0, $"{problems.Count} sample file(s) differ from before:\n" + string.Join("\n", problems));
    }

    private static async Task CheckSampleAsync(string samplePath, ReferenceSet references, string expected, CancellationToken cancellationToken)
    {
        string text = (await File.ReadAllTextAsync(samplePath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        CheckedFile checkedFile = Checker.Check(Parser.Parse(new SourceFile(samplePath, text)), references);
        Diagnostic[] all = [.. checkedFile.AllDiagnostics];
        string[] threadCodes = [.. all.Select(static d => d.Code).Where(IsThreadCode).Distinct(StringComparer.Ordinal)];
        Check.True(threadCodes.Length == 0, "a thread rule code appeared: " + string.Join(",", threadCodes));
        Check.Equal(expected, Summary(all), "diagnostics (code:severity@line:column) compared with before");
    }

    private static string Summary(Diagnostic[] diagnostics) =>
        string.Join(",", diagnostics.Select(static d => $"{d.Code}:{d.Severity}@{d.Location.Start.Line}:{d.Location.Start.Column}"));

    private static bool IsThreadCode(string code) =>
        code.StartsWith("AGNI", StringComparison.Ordinal)
        && int.TryParse(code.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
        && number is >= FirstThreadCode and <= LastThreadCode;

    private static bool IsThreadCodeSample(string path)
    {
        string name = Path.GetFileName(path);
        int dash = name.IndexOf('-', StringComparison.Ordinal);
        return string.Equals(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))), "F04-diagnostics", StringComparison.Ordinal)
            && dash > 0 && IsThreadCode(name[..dash]);
    }

    private static string[] SamplePaths(string testsRoot) =>
    [
        .. Directory.EnumerateDirectories(testsRoot)
            .Where(static folder => GroupId.IsValid(Path.GetFileName(folder)) && Path.GetFileName(folder) is not ("F30-keepers" or "F31-parallel"))
            .Select(static folder => Path.Combine(folder, "Samples"))
            .Where(Directory.Exists)
            .SelectMany(static folder => Directory.EnumerateFiles(folder, "*.agni", SearchOption.AllDirectories))
            .Where(static path => !IsThreadCodeSample(path))
            .Order(StringComparer.Ordinal),
    ];

    private static async Task<Dictionary<string, string>> ReadBaselineAsync(string testsRoot, CancellationToken cancellationToken)
    {
        string path = Path.Combine(testsRoot, "F31-parallel", BaselineFileName);
        string[] lines = await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false);
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in lines.Where(static line => line.Length > 0))
        {
            int split = line.IndexOf(Separator, StringComparison.Ordinal);
            Check.True(split > 0, $"{BaselineFileName} has a line without '{Separator.Trim()}': {line}");
            baseline.Add(line[..split], line[(split + Separator.Length)..]);
        }

        return baseline;
    }
}
