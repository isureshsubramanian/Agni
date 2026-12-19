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

    public static int ToInt32(long value, string member, int argument, SourceLocation location)
    {
        if (value < int.MinValue || value > int.MaxValue)
        {
            FailTooBig(member, argument, location);
        }

        return (int)value;
    }

    public static bool FitsInt32(long value) => value >= int.MinValue && value <= int.MaxValue;

    public static string TooBigDetails(string member, int argument)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member + " (argument " + argument.ToString(System.Globalization.CultureInfo.InvariantCulture) + " must be from -2147483648 to 2147483647)";
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Failed(Exception error, string member, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ForeignFailed, location, FailedDetails(error, member));

    public static string FailedDetails(Exception error, string member)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(member);
        return member + " (" + ErrorKind(error) + ")";
    }

    public static string ErrorKind(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Type kind = error.GetType();
        return kind.FullName ?? kind.Name;
    }

    public static string AbsentDetails(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailTooBig(string member, int argument, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ForeignNumberTooBig, location, TooBigDetails(member, argument));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailAbsent(string member, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ForeignGaveAbsent, location, AbsentDetails(member));
}
