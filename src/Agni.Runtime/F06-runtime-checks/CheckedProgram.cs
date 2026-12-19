using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class CheckedProgram
{
    public const int SmallestExitCode = 0;

    public const int LargestExitCode = 255;

    private const double SmallestWhole = -9_223_372_036_854_775_808.0;

    private const double PastLargestWhole = 9_223_372_036_854_775_808.0;

    public static long Round(double value, SourceLocation location)
    {
        if (!TryRound(value, out long rounded))
        {
            FailRound(value, location);
        }

        return rounded;
    }

    public static bool TryRound(double value, out long rounded)
    {
        double nearest = Math.Round(value, MidpointRounding.AwayFromZero);
        if (double.IsNaN(nearest) || nearest < SmallestWhole || nearest >= PastLargestWhole)
        {
            rounded = 0;
            return false;
        }

        rounded = (long)nearest;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ShiftLeft(long value, long count, SourceLocation location)
    {
        if (!IsShiftCount(count))
        {
            FailShift(value, "<<", count, location);
        }

        return value << (int)count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ShiftRight(long value, long count, SourceLocation location)
    {
        if (!IsShiftCount(count))
        {
            FailShift(value, ">>", count, location);
        }

        return value >> (int)count;
    }

    public static long PromiseShiftLeft(long value, long count, string function, SourceLocation location)
    {
        long shifted = ShiftLeft(value, count, location);
        if (LosesBits(value, count))
        {
            ProgramStop.Stop(StopKind.PromiseBitsLost, location, BitsLostDetails(function));
        }

        return shifted;
    }

    public static bool LosesBits(long value, long count) => IsShiftCount(count) && (value << (int)count) >> (int)count != value;

    public static string BitsLostDetails(string function) => "a '<<' in the promise of " + function + " lost bits";

    public static void Assert(bool condition, string description, SourceLocation location)
    {
        if (!condition)
        {
            ProgramStop.Stop(StopKind.AssertFailed, location, description);
        }
    }

    public static void Present(bool present, SourceLocation location)
    {
        if (!present)
        {
            CheckedAccess.FailAbsent(location);
        }
    }

    [DoesNotReturn]
    public static void Failed(string failure, SourceLocation location) =>
        ProgramStop.Stop(StopKind.UnwrappedFailure, location, failure);

    public static int ExitCode(long value, string function, SourceLocation location)
    {
        if (!IsExitCode(value))
        {
            ProgramStop.Stop(StopKind.ExitCodeOutOfRange, location, ExitCodeDetails(value, function));
        }

        return (int)value;
    }

    public static string RoundDetails(double value) => "(" + AgniText.OfFloat(value) + ").round()";

    public static string ShiftDetails(long value, string op, long count) =>
        value.ToString(CultureInfo.InvariantCulture) + " " + op + " " + count.ToString(CultureInfo.InvariantCulture);

    public static string ExitCodeDetails(long value, string function) =>
        function + " returned " + value.ToString(CultureInfo.InvariantCulture);

    public static bool IsShiftCount(long count) => (ulong)count <= 63;

    public static bool IsExitCode(long value) => value is >= SmallestExitCode and <= LargestExitCode;

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailRound(double value, SourceLocation location) =>
        ProgramStop.Stop(StopKind.DecimalDoesNotFit, location, RoundDetails(value));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailShift(long value, string op, long count, SourceLocation location) =>
        ProgramStop.Stop(StopKind.ShiftOutOfRange, location, ShiftDetails(value, op, count));
}
