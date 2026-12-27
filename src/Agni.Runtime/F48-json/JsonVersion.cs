using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class JsonVersion
{
    public const string Oldest = "11.0.1";

    public const int Major = 11;

    private static readonly bool IsSafe = Refusal(Environment.Version) is null;

    public static string? Refusal(Version found) => Refusal(found, RuntimeFeature.IsDynamicCodeSupported);

    internal static string? Refusal(Version found, bool dynamicCodeSupported)
    {
        ArgumentNullException.ThrowIfNull(found);
        return found >= new Version(Oldest)
            ? null
            : "JSON needs .NET " + Oldest + " or later, and this program is running on .NET " + found
                + ", which has known security holes; "
                + (dynamicCodeSupported
                    ? "install the newest .NET 11 and start the program again"
                    : "build the program again with an up-to-date Agni and .NET")
                + "; JSON was asked for";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(SourceLocation location)
    {
        if (!IsSafe)
        {
            ProgramStop.Stop(StopKind.DotNetTooOld, location.File is null ? SizeLimit.Caller() : location, Refusal(Environment.Version)!);
        }
    }
}
