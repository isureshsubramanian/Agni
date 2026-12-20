using Agni.Tests.Foundation;

namespace Agni.Tests.Interfaces;

internal static class InterfaceSamples
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(Repo.Root, "tests", "F27-interfaces", "Samples", name + ".agni"))
            .ReplaceLineEndings("\n");
}
