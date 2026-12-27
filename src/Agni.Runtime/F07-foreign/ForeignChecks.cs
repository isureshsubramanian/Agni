using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Agni.Runtime;

public static class ForeignChecks
{
    public static object NotAbsentObject(object? value, string member, SourceLocation location)
    {
        if (value is null)
        {
            FailAbsent(member, location);
        }

        return value;
    }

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

    public static short ToInt16(long value, string member, int argument, SourceLocation location)
    {
        if (!FitsInteger(value, "System.Int16"))
        {
            ProgramStop.Stop(StopKind.ForeignNumberTooBig, location, IntegerDetails(member, argument, "System.Int16"));
        }

        return (short)value;
    }

    public static sbyte ToSByte(long value, string member, int argument, SourceLocation location)
    {
        if (!FitsInteger(value, "System.SByte"))
        {
            ProgramStop.Stop(StopKind.ForeignNumberTooBig, location, IntegerDetails(member, argument, "System.SByte"));
        }

        return (sbyte)value;
    }

    public static ushort ToUInt16(long value, string member, int argument, SourceLocation location)
    {
        if (!FitsInteger(value, "System.UInt16"))
        {
            ProgramStop.Stop(StopKind.ForeignNumberTooBig, location, IntegerDetails(member, argument, "System.UInt16"));
        }

        return (ushort)value;
    }

    public static uint ToUInt32(long value, string member, int argument, SourceLocation location)
    {
        if (!FitsInteger(value, "System.UInt32"))
        {
            ProgramStop.Stop(StopKind.ForeignNumberTooBig, location, IntegerDetails(member, argument, "System.UInt32"));
        }

        return (uint)value;
    }

    public static (long Min, long Max) Bounds(string type) => type switch
    {
        "System.Int16" => (short.MinValue, short.MaxValue),
        "System.SByte" => (sbyte.MinValue, sbyte.MaxValue),
        "System.UInt16" => (ushort.MinValue, ushort.MaxValue),
        "System.UInt32" => (uint.MinValue, uint.MaxValue),
        _ => (int.MinValue, int.MaxValue),
    };

    public static bool FitsInteger(long value, string type) => value >= Bounds(type).Min && value <= Bounds(type).Max;

    public static string IntegerDetails(string member, int argument, string type) =>
        FormattableString.Invariant($"{member} (argument {argument} must be from {Bounds(type).Min} to {Bounds(type).Max})");

    public static AgniList<T> CopyArray<T>(T[]? items, string member, SourceLocation location)
    {
        if (items is null)
        {
            FailAbsent(member, location);
        }

        var copied = new AgniList<T>(items.Length);
        foreach (T item in items)
        {
            if (item is null)
            {
                FailAbsent(member, location);
            }

            copied.Add((T)TextBoundary.Repair(item)!);
        }

        return copied;
    }

    public static bool FitsInt32(long value) => value >= int.MinValue && value <= int.MaxValue;

    public static string TooBigDetails(string member, int argument)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member + " (argument " + argument.ToString(System.Globalization.CultureInfo.InvariantCulture) + " must be from -2147483648 to 2147483647)";
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Failed(Exception error, string member, SourceLocation location)
    {
        PassOnStop(error);
        ProgramStop.Stop(StopKind.ForeignFailed, location, FailedDetails(error, member));
    }

    public static string CaughtKind(Exception error)
    {
        PassOnStop(error);
        return ErrorKind(error);
    }

    private static void PassOnStop(Exception error)
    {
        if (StopIn(error) is { } stop)
        {
            ExceptionDispatchInfo.Throw(stop);
        }
    }

    private static AgniStopException? StopIn(Exception? error)
    {
        while (error is not null)
        {
            switch (error)
            {
                case AgniStopException stop:
                    return stop;
                case AggregateException several:
                    return several.InnerExceptions.Select(StopIn).FirstOrDefault(static stop => stop is not null);
                default:
                    error = error.InnerException;
                    break;
            }
        }

        return null;
    }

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
