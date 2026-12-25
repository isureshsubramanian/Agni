using Agni.Emit;
using Agni.Semantics;

namespace Agni.Cli;

internal static class ProjectTarget
{
    private static readonly AsyncLocal<TargetProfile?> Chosen = new();

    private static readonly AsyncLocal<string?> ChosenNamespace = new();

    private static readonly AsyncLocal<ProjectPackages?> ChosenProject = new();

    private static readonly AsyncLocal<DatabaseSettings?> ChosenDatabase = new();

    public static DatabaseSettings? DatabaseSettings => ChosenDatabase.Value;

    public static TargetProfile Current => Chosen.Value ?? TargetProfiles.Default;

    public static ProjectPackages? Project => ChosenProject.Value;

    public static string? Namespace => ChosenNamespace.Value;

    public static void UseProject(ProjectFile project, string fullPath, string shownPath, string text, DatabaseSettings? databaseSettings, bool checkUnusedPackages = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        Chosen.Value = project.Target;
        ChosenNamespace.Value = CodeGenerator.NamespaceFor(project.Name);
        ChosenDatabase.Value = databaseSettings;
        ChosenProject.Value = new ProjectPackages(project, fullPath, shownPath, text, PackageLibraries.Begin()) { ChecksUnusedPackages = checkUnusedPackages };
    }

    public static void Use(TargetProfile profile) => Chosen.Value = profile;

    public static void Use(ProjectFile project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Chosen.Value = project.Target;
        ChosenNamespace.Value = CodeGenerator.NamespaceFor(project.Name);
    }
}
