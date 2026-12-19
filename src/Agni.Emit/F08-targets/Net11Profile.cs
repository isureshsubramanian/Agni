namespace Agni.Emit;

internal static class Net11Profile
{
    public static TargetProfile Create() => new("net11.0", 11, [Capabilities.RuntimeAsync]);
}
