using Agni.TestRunner;

namespace Agni.Tests.Foundation;

internal static class Repo
{
    public static string Root =>
        FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)
        ?? throw new CheckFailedException("The repository root (the folder with feature-map.json) was not found.");

    public static string PlantedProgram
    {
        get
        {
            string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string configuration = Path.GetFileName(here);
            string bin = Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;
            return Path.Combine(bin, "Planted", configuration, "Planted.dll");
        }
    }

    public static Task<ProcessResult> RunPlantedAsync(CancellationToken cancellationToken, params string[] arguments) =>
        ProcessRun.RunAsync(ProcessRun.DotnetPath(), [PlantedProgram, .. arguments], Root, environment: null, cancellationToken);

    public static string NewTempFolder(string name)
    {
        string path = Path.Combine(Path.GetTempPath(), "agni-tests", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
