using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Records;

internal static class RecordsKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F09-records", "Samples", "records-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static async Task SampleRunsAsync(string name, string expected, CancellationToken cancellationToken)
    {
        string source = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
        await BehaviourKit.SameAsInterpreterAsync("rec" + name, source, expected, 0, null, cancellationToken).ConfigureAwait(false);
    }

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("rec" + name, source, expected, 0, null, cancellationToken);
}
