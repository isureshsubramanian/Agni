using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static partial class AgniText
{
    public static long Length(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> units = text.AsSpan();
        int first = units.IndexOfAnyInRange('\uD800', '\uDFFF');
        if (first < 0)
        {
            return units.Length;
        }

        long count = first;
        int i = first;
        while (i < units.Length)
        {
            i += IsPair(units, i) ? 2 : 1;
            count++;
        }

        return count;
    }

    public static string Part(string text, long start, long end, string where, SourceLocation location)
    {
        string? part = TryPart(text, start, end);
        if (part is null)
        {
            FailIndex(where, location);
        }

        return part;
    }

    public static string At(string text, long index, string where, SourceLocation location)
    {
        string? part = TryAt(text, index);
        if (part is null)
        {
            FailIndex(where, location);
        }

        return part;
    }

    public static string? TryAt(string text, long index) =>
        index < 0 || index == long.MaxValue ? null : TryPart(text, index, index + 1);

    public static string? TryPart(string text, long start, long end)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (start < 0 || end < start || end - start > text.Length)
        {
            return null;
        }

        ReadOnlySpan<char> units = text.AsSpan();
        if (units.IndexOfAnyInRange('\uD800', '\uDFFF') < 0)
        {
            return end > units.Length ? null : text.Substring((int)start, (int)(end - start));
        }

        int from = UnitOffset(units, start);
        int to = from < 0 ? -1 : UnitOffset(units, end - start, from);
        return to < 0 ? null : text[from..to];
    }

    public static bool Contains(string text, string part)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(part);
        if (part.Length == 0)
        {
            return true;
        }

        ReadOnlySpan<char> units = text.AsSpan();
        int from = 0;
        while (from <= units.Length - part.Length)
        {
            int found = units[from..].IndexOf(part.AsSpan(), StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            int at = from + found;
            if (IsBoundary(units, at) && IsBoundary(units, at + part.Length))
            {
                return true;
            }

            from = at + 1;
        }

        return false;
    }

    public static bool StartsWith(string text, string part)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(part);
        return text.AsSpan().StartsWith(part.AsSpan(), StringComparison.Ordinal) && IsBoundary(text.AsSpan(), part.Length);
    }

    public static bool EndsWith(string text, string part)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(part);
        return text.AsSpan().EndsWith(part.AsSpan(), StringComparison.Ordinal) && IsBoundary(text.AsSpan(), text.Length - part.Length);
    }

    private static int UnitOffset(ReadOnlySpan<char> units, long count, int from = 0)
    {
        int i = from;
        for (long seen = 0; seen < count; seen++)
        {
            if (i >= units.Length)
            {
                return -1;
            }

            i += IsPair(units, i) ? 2 : 1;
        }

        return i;
    }

    private static bool IsPair(ReadOnlySpan<char> units, int i) =>
        char.IsHighSurrogate(units[i]) && i + 1 < units.Length && char.IsLowSurrogate(units[i + 1]);

    private static bool IsBoundary(ReadOnlySpan<char> units, int at) =>
        at <= 0 || at >= units.Length || !(char.IsHighSurrogate(units[at - 1]) && char.IsLowSurrogate(units[at]));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailIndex(string where, SourceLocation location) =>
        ProgramStop.Stop(StopKind.TextIndexOutOfRange, location, where);
}
