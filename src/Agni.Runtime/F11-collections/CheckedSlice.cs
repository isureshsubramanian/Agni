using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class CheckedSlice
{
    public static bool Fits(long start, long end, long count) => start >= 0 && end >= start && end <= count;

    public static string Details(long start, long end, long count) =>
        "a list of " + count.ToString(CultureInfo.InvariantCulture) + " items with range "
        + start.ToString(CultureInfo.InvariantCulture) + ".." + end.ToString(CultureInfo.InvariantCulture);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fail(long start, long end, long count, SourceLocation location) =>
        ProgramStop.Stop(StopKind.IndexOutOfRange, location, Details(start, end, count));
}
