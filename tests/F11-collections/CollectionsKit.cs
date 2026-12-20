using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Collections;

internal static class CollectionsKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F11-collections", "Samples", name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static string WithMain(string body) => "fn main() {\n" + body + "\n}\n";

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f11" + name, source, expected, 0, null, cancellationToken);

    public static async Task RunRowsAsync(
        (string Label, string Source, string Output)[] rows,
        CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            try
            {
                await RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"[{row.Label}] {exception.Message}", exception);
            }
        }
    }

    public static Task StopsAsync(string name, string source, string output, string stop, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f11" + name, source, output, 70, stop, cancellationToken);
}
