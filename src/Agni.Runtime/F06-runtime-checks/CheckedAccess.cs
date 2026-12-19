using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class CheckedAccess
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Index(long index, int count, SourceLocation location)
    {
        if ((ulong)index >= (uint)count)
        {
            FailIndex(index, count, location);
        }

        return (int)index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Unwrap<T>(T? value, SourceLocation location)
        where T : class
    {
        if (value is null)
        {
            FailAbsent(location);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Unwrap<T>(T? value, SourceLocation location)
        where T : struct
    {
        if (!value.HasValue)
        {
            FailAbsent(location);
        }

        return value.GetValueOrDefault();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FailAbsent(SourceLocation location) =>
        ProgramStop.Stop(StopKind.AbsentValue, location, string.Empty);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailIndex(long index, int count, SourceLocation location) =>
        ProgramStop.Stop(
            StopKind.IndexOutOfRange,
            location,
            ListOf(count) + " with index " + index.ToString(CultureInfo.InvariantCulture));

    public static string ListOf(long count) =>
        "a list of " + count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " item" : " items");
}
