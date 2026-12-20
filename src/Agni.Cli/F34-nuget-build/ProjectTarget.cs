using Agni.Emit;

namespace Agni.Cli;

internal static class ProjectTarget
{
    private static readonly AsyncLocal<TargetProfile?> Chosen = new();

    public static TargetProfile Current => Chosen.Value ?? TargetProfiles.Default;

    public static void Use(TargetProfile profile) => Chosen.Value = profile;
}
