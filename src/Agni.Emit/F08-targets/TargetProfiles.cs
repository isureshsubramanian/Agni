namespace Agni.Emit;

public static class TargetProfiles
{
    public static IReadOnlyList<TargetProfile> All { get; } = [Net11Profile.Create()];

    public static TargetProfile Default => All[0];
}
