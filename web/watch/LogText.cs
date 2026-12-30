using System.Globalization;
using System.Text;

namespace AgniWatch;

internal static class LogText
{
    private const int Limit = 512;
    private const int MostSpaces = 3;
    private const string Cut = "[cut]";

    public static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        ReadOnlySpan<char> text = value.AsSpan();
        int query = text.IndexOf('?');
        if (query >= 0)
        {
            text = text[..query];
        }

        if (HasKey(text))
        {
            return Secret.Removed;
        }

        StringBuilder clean = new(Math.Min(text.Length, Limit));
        for (int position = 0; position < text.Length;)
        {
            bool valid = Rune.TryGetRuneAt(value, position, out Rune rune);
            int size = valid ? rune.Utf16SequenceLength : 1;
            bool escape = !valid || MustEscape(rune);
            int needed = escape ? size * 6 : size;
            int limit = position + size == text.Length ? Limit : Limit - Cut.Length;
            if (clean.Length + needed > limit)
            {
                clean.Append(Cut);
                break;
            }

            ReadOnlySpan<char> part = text.Slice(position, size);
            if (escape)
            {
                foreach (char unit in part)
                {
                    clean.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:X4}");
                }
            }
            else
            {
                clean.Append(part);
            }

            position += size;
        }

        return clean.ToString();
    }

    public static string Show(string value)
    {
        StringBuilder shown = new(value.Length);
        int spaces = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (shown.Length >= 2 * Limit)
            {
                shown.Append(Cut);
                break;
            }

            spaces = Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator ? spaces + 1 : 0;
            if (spaces > MostSpaces)
            {
                continue;
            }

            if (rune.Value != '\\' && MustEscape(rune))
            {
                shown.Append(CultureInfo.InvariantCulture, $"\\u{rune.Value:X4}");
            }
            else
            {
                shown.Append(rune);
            }
        }

        return shown.ToString();
    }

    private static bool HasKey(ReadOnlySpan<char> text)
    {
        int digits = 0;
        foreach (char letter in text)
        {
            digits = char.IsAsciiHexDigit(letter) ? digits + 1 : 0;
            if (digits == 64)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MustEscape(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
        || rune.Value is '\\' or 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0
            or >= 0xFFF0 and <= 0xFFF8 or >= 0xE0000 and <= 0xE0FFF;
}
