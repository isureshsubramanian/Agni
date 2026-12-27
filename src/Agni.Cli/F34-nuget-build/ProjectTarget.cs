using Agni.Emit;
using Agni.Semantics;

namespace Agni.Cli;

internal static class ProjectTarget
{
    private static readonly AsyncLocal<TargetProfile?> Chosen = new();

    private static readonly AsyncLocal<string?> ChosenNamespace = new();

    private static readonly AsyncLocal<ProjectPackages?> ChosenProject = new();

    private static readonly AsyncLocal<LibrarySettings?> ChosenLibrary = new();

    public static LibrarySettings? LibrarySettings => ChosenLibrary.Value;

    public static TargetProfile Current => Chosen.Value ?? TargetProfiles.Default;

    public static ProjectPackages? Project => ChosenProject.Value;

    public static string? Namespace => ChosenNamespace.Value;

    public static void UseProject(ProjectFile project, string fullPath, string shownPath, string text, LibrarySettings? librarySettings)
    {
        ArgumentNullException.ThrowIfNull(project);
        Chosen.Value = project.Target;
        ChosenNamespace.Value = CodeGenerator.NamespaceFor(project.Name);
        ChosenLibrary.Value = librarySettings;
        ChosenProject.Value = new ProjectPackages(project, fullPath, shownPath, text, PackageLibraries.Begin());
    }

    public static void Use(TargetProfile profile) => Chosen.Value = profile;

    public static void Use(ProjectFile project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Chosen.Value = project.Target;
        ChosenNamespace.Value = CodeGenerator.NamespaceFor(project.Name);
    }
}
