using Agni.Emit;

namespace Agni.Cli;

internal static class ProjectTarget
{
    private static readonly AsyncLocal<TargetProfile?> Chosen = new();

    private static readonly AsyncLocal<string?> ChosenNamespace = new();

    public static TargetProfile Current => Chosen.Value ?? TargetProfiles.Default;

    public static string? Namespace => ChosenNamespace.Value;

    public static void Use(TargetProfile profile) => Chosen.Value = profile;

    public static void Use(ProjectFile project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Chosen.Value = project.Target;
        ChosenNamespace.Value = CodeGenerator.NamespaceFor(project.Name);
    }
}
