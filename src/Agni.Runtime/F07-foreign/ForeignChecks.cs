using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class ForeignChecks
{
    public static string NotAbsent(string? value, string member, SourceLocation location)
    {
        if (value is null)
        {
            FailAbsent(member, location);
        }

        return value;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Failed(Exception error, string member, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ForeignFailed, location, FailedDetails(error, member));

    public static string FailedDetails(Exception error, string member)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(member);
        return member + " (" + error.GetType().FullName + ")";
    }

    public static string AbsentDetails(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailAbsent(string member, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ForeignGaveAbsent, location, AbsentDetails(member));
}
