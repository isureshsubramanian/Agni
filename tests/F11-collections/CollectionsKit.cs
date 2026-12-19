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

    public static Task StopsAsync(string name, string source, string output, string stop, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f11" + name, source, output, 70, stop, cancellationToken);
}
