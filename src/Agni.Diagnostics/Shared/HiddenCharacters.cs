using System.Globalization;
using System.Text;

namespace Agni.Diagnostics;

public static class HiddenCharacters
{
    private const int BlackFlag = 0x1F3F4;

    private const int EndOfTag = 0xE007F;

    public static IReadOnlyList<(int Start, int Length, int Value)> Find(ReadOnlySpan<char> text)
    {
        var found = new List<(int Start, int Length, int Value)>();
        if (text.IndexOfAnyExceptInRange(' ', '~') < 0)
        {
            return found;
        }

        int previous = 0;
        bool rightToLeft = HasRightToLeft(text);
        for (int i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text[i..], out Rune rune, out int length) != System.Buffers.OperationStatus.Done)
            {
                (rune, length) = (Rune.ReplacementChar, 1);
            }

            if (rune.Value == BlackFlag)
            {
                length += FlagTags(text[(i + length)..]);
            }

            bool hidden = rune.Value switch
            {
                0x061C or 0x200E or 0x200F => !rightToLeft,
                0x200C or 0x200D => !Joins(previous),
                >= 0xFE00 and <= 0xFE0F => !Varies(previous),
                >= 0xE0100 and <= 0xE01EF => !IsHan(previous),
                _ => AlwaysHidden(rune.Value),
            };
            if (hidden)
            {
                found.Add((i, length, rune.Value));
            }

            previous = hidden ? 0 : rune.Value;
            i += length;
        }

        return found;
    }

    public static string Shown(string text, Func<int, string> show)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(show);
        var shown = new StringBuilder(text.Length);
        int from = 0;
        foreach ((int start, int length, int value) in Find(text))
        {
            shown.Append(text, from, start - from).Append(show(value));
            from = start + length;
        }

        return from == 0 ? text : shown.Append(text, from, text.Length - from).ToString();
    }

    private static bool AlwaysHidden(int value) => value switch
    {
        '\t' or '\n' or '\r' => false,
        < 0x20 or (>= 0x7F and <= 0x9F) => true,
        0x00AD or 0x115F or 0x1160 or 0x180E or 0x200B or 0x3164 or 0xFEFF or 0xFFA0 => true,
        (>= 0x2028 and <= 0x202E) or (>= 0x2060 and <= 0x206F) or (>= 0xFFF9 and <= 0xFFFB) or (>= 0x1D173 and <= 0x1D17A) => true,
        >= 0xE0000 and <= 0xE007F => true,
        _ => false,
    };

    private static bool Joins(int previous) => previous > 0x7F && Rune.GetUnicodeCategory(new Rune(previous)) is
        UnicodeCategory.OtherLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.UppercaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol;

    private static bool Varies(int previous) =>
        previous is (>= '0' and <= '9') or '#' or '*'
        || (previous > 0x7F && previous is not (>= 0xFE00 and <= 0xFE0F) and not (>= 0xE0100 and <= 0xE01EF) and not 0x200C and not 0x200D);

    private static bool IsHan(int value) => value is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF);

    private static bool HasRightToLeft(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c is (>= '\u0590' and <= '\u08FF' and not '\u061C') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and < '\uFEFF'))
            {
                return true;
            }
        }

        return false;
    }

    private static int FlagTags(ReadOnlySpan<char> text)
    {
        int length = 0;
        for (int tags = 0; tags <= 6 && Rune.DecodeFromUtf16(text[length..], out Rune rune, out int used) == System.Buffers.OperationStatus.Done; tags++)
        {
            length += used;
            if (rune.Value == EndOfTag)
            {
                return tags >= 3 ? length : 0;
            }

            if (rune.Value is not ((>= 0xE0030 and <= 0xE0039) or (>= 0xE0061 and <= 0xE007A)))
            {
                return 0;
            }
        }

        return 0;
    }
}
