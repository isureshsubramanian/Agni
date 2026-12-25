using System.Globalization;
using System.Text;

namespace Agni.Semantics;

internal static class FrameworkTables
{
    internal const string Prefix = "agni_";

    private static readonly (string Marked, char Plain)[] Marks =
    [
        ("\u00e0\u00e1\u00e2\u00e3\u00e4\u00e5\u0101\u0103\u0105\u01ce", 'a'),
        ("\u011d\u011f\u0121\u0123\u01e7", 'g'),
        ("\u00f1\u0144\u0146\u0148", 'n'),
        ("\u00ec\u00ed\u00ee\u00ef\u0129\u012b\u012d\u012f\u0130\u0131\u01d0", 'i'),
    ];

    internal static bool IsFramework(string name)
    {
        int matched = 0;
        foreach (char written in name)
        {
            char letter = Plain(written);
            if (letter != '_' && !char.IsLetterOrDigit(letter))
            {
                continue;
            }

            if (letter != Prefix[matched])
            {
                return false;
            }

            if (++matched == Prefix.Length)
            {
                return true;
            }
        }

        return false;
    }

    private static char Plain(char written)
    {
        char letter = char.ToLowerInvariant(written is >= '\uff01' and <= '\uff5e' ? (char)(written - 0xfee0) : written);
        foreach ((string marked, char plain) in Marks)
        {
            if (marked.Contains(letter, StringComparison.Ordinal))
            {
                return plain;
            }
        }

        return letter;
    }

    internal static string? InText(string text)
    {
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && (text[i] == '_' || char.IsLetterOrDigit(text[i])))
            {
                continue;
            }

            if (IsFramework(text[start..i]))
            {
                return text[start..i];
            }

            start = i + 1;
        }

        return null;
    }

    internal static string Decoded(string quoted, char mark)
    {
        var name = new StringBuilder(quoted.Length);
        for (int i = 0; i < quoted.Length; i++)
        {
            int digits = i + 1 < quoted.Length && quoted[i + 1] == '+' ? 6 : 4;
            int first = digits == 6 ? i + 2 : i + 1;
            if (quoted[i] == mark && first + digits <= quoted.Length
                && int.TryParse(quoted.AsSpan(first, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code) && Rune.IsValid(code))
            {
                name.Append(new Rune(code));
                i = first + digits - 1;
                continue;
            }

            name.Append(quoted[i]);
        }

        return name.ToString();
    }
}
