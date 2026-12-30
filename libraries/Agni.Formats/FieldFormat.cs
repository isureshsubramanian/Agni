using System.Diagnostics;
using System.Reflection;

namespace Agni.Formats;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class FieldPatternAttribute(string pattern) : Attribute
{
    internal string Pattern { get; } = pattern;
}

public enum FormatResult { InvalidPattern, Match, NoMatch, LimitExceeded, TimedOut, InvalidInput }

public static class FieldFormat
{
    private const int MaxPattern = 128;
    private const int MaxWidth = 256;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(50);

    private static class Pattern<T>
    {
        internal static readonly (Slot[] Slots, FormatResult? Error) Format =
            Read(typeof(T).GetCustomAttribute<FieldPatternAttribute>(inherit: false)?.Pattern);
    }

    private readonly record struct Slot(char Low, char High);

    public static FormatResult Check<T>(string? value)
    {
        var format = Pattern<T>.Format;
        if (format.Error is { } error)
        {
            return error;
        }

        if (value is null)
        {
            return FormatResult.InvalidInput;
        }

        if (value.Length > MaxWidth)
        {
            return FormatResult.LimitExceeded;
        }

        if (value.Length != format.Slots.Length)
        {
            return FormatResult.NoMatch;
        }

        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < value.Length; i++)
        {
            Slot slot = format.Slots[i];
            if (value[i] < slot.Low || value[i] > slot.High)
            {
                return FormatResult.NoMatch;
            }

            if (Stopwatch.GetElapsedTime(start) >= Budget)
            {
                return FormatResult.TimedOut;
            }
        }

        return FormatResult.Match;
    }

    private static (Slot[], FormatResult?) Read(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return ([], FormatResult.InvalidPattern);
        }

        if (pattern.Length > MaxPattern)
        {
            return ([], FormatResult.LimitExceeded);
        }

        List<Slot> slots = [];
        ReadOnlySpan<char> rest = pattern;
        while (!rest.IsEmpty)
        {
            if (!TakeSlot(ref rest, out Slot slot))
            {
                return ([], FormatResult.InvalidPattern);
            }

            int count = 1;
            if (rest is ['{', ..])
            {
                rest = rest[1..];
                if (rest.IsEmpty || rest[0] is < '1' or > '9')
                {
                    return ([], FormatResult.InvalidPattern);
                }

                count = 0;
                while (!rest.IsEmpty && char.IsAsciiDigit(rest[0]))
                {
                    count = count * 10 + (rest[0] - '0');
                    if (count > MaxWidth)
                    {
                        return ([], FormatResult.LimitExceeded);
                    }

                    rest = rest[1..];
                }

                if (rest is not ['}', ..])
                {
                    return ([], FormatResult.InvalidPattern);
                }

                rest = rest[1..];
            }

            if (count > MaxWidth - slots.Count)
            {
                return ([], FormatResult.LimitExceeded);
            }

            for (int i = 0; i < count; i++)
            {
                slots.Add(slot);
            }
        }

        return (slots.ToArray(), null);
    }

    private static bool TakeSlot(ref ReadOnlySpan<char> rest, out Slot slot)
    {
        const string Special = @"\.^$|?*+()[]{}";
        if (rest is ['[', var low, '-', var high, ']', ..] && low <= high
            && (char.IsAsciiDigit(low) && char.IsAsciiDigit(high)
                || char.IsAsciiLetterUpper(low) && char.IsAsciiLetterUpper(high)
                || char.IsAsciiLetterLower(low) && char.IsAsciiLetterLower(high)))
        {
            slot = new Slot(low, high);
            rest = rest[5..];
            return true;
        }

        if (rest is ['\\', var escaped, ..] && Special.Contains(escaped, StringComparison.Ordinal))
        {
            rest = rest[1..];
        }
        else if (rest[0] is < ' ' or > '~' || Special.Contains(rest[0], StringComparison.Ordinal))
        {
            slot = default;
            return false;
        }

        slot = new Slot(rest[0], rest[0]);
        rest = rest[1..];
        return true;
    }
}
