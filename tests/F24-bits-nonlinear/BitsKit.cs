using Agni.Tests.Foundation;

namespace Agni.Tests.Bits;

internal static class BitsKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F24-bits-nonlinear", "Samples", "f24-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static string KitPath(string file) => Path.Combine(Repo.Root, "skills", "agni", file);
}
