using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class CheckedInt
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Add(long left, long right, SourceLocation location)
    {
        long sum = unchecked(left + right);
        if (((left ^ sum) & (right ^ sum)) < 0)
        {
            FailOverflow(left, "+", right, location);
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Subtract(long left, long right, SourceLocation location)
    {
        long difference = unchecked(left - right);
        if (((left ^ right) & (left ^ difference)) < 0)
        {
            FailOverflow(left, "-", right, location);
        }

        return difference;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(long left, long right, SourceLocation location)
    {
        long high = Math.BigMul(left, right, out long low);
        if (high != (low >> 63))
        {
            FailOverflow(left, "*", right, location);
        }

        return low;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Divide(long left, long right, SourceLocation location)
    {
        if (right == 0 || (right == -1 && left == long.MinValue))
        {
            FailDivide(left, "/", right, location);
        }

        return left / right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Remainder(long left, long right, SourceLocation location)
    {
        if (right == 0 || (right == -1 && left == long.MinValue))
        {
            FailDivide(left, "%", right, location);
        }

        return left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Negate(long value, SourceLocation location)
    {
        if (value == long.MinValue)
        {
            FailNegate(value, location);
        }

        return -value;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailOverflow(long left, string op, long right, SourceLocation location) =>
        ProgramStop.Stop(StopKind.Overflow, location, Expression(left, op, right));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailDivide(long left, string op, long right, SourceLocation location) =>
        ProgramStop.Stop(right == 0 ? StopKind.DivisionByZero : StopKind.Overflow, location, Expression(left, op, right));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailNegate(long value, SourceLocation location) =>
        ProgramStop.Stop(StopKind.Overflow, location, "-(" + value.ToString(CultureInfo.InvariantCulture) + ")");

    private static string Expression(long left, string op, long right) =>
        left.ToString(CultureInfo.InvariantCulture) + " " + op + " " + right.ToString(CultureInfo.InvariantCulture);
}
