using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class JsonVersion
{
    public const string Oldest = "11.0.1";

    public const int Major = 11;

    private static readonly bool IsSafe = Refusal(Environment.Version) is null;

    public static string? Refusal(Version found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return found >= new Version(Oldest)
            ? null
            : "JSON needs .NET " + Oldest + " or later, and this program is running on .NET " + found
                + ", which has known security holes; install the newest .NET 11 and start the program again; JSON was asked for";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check()
    {
        if (!IsSafe)
        {
            ProgramStop.Stop(StopKind.DotNetTooOld, SizeLimit.Caller(), Refusal(Environment.Version)!);
        }
    }
}
