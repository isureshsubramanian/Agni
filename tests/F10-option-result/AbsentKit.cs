using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.OptionResult;

internal static class AbsentKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F10-option-result", "Samples", name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static async Task SampleRunsAsync(string name, string expected, CancellationToken cancellationToken)
    {
        string source = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
        await BehaviourKit.SameAsInterpreterAsync("f10" + name.Replace("-", string.Empty, StringComparison.Ordinal), source, expected, 0, null, cancellationToken).ConfigureAwait(false);
    }

    public static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f10" + name, source, expected, 0, null, cancellationToken);
}
