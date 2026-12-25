using System.Globalization;
using System.Text;

namespace Agni.Runtime;

internal static class WebRouteSpelling
{
    public static bool IsFrameworkWord(string piece) => piece is "account" or "health";

    public static bool IsPathStep(string piece) => piece is "." or "..";

    public static string Plain(string piece)
    {
        if (!piece.Contains('%', StringComparison.Ordinal))
        {
            return piece;
        }

        var plain = new StringBuilder(piece.Length);
        int at = 0;
        while (at < piece.Length)
        {
            if (piece[at] == '%' && at + 2 < piece.Length
                && byte.TryParse(piece.AsSpan(at + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte code)
                && NeedsNoEncoding((char)code))
            {
                plain.Append((char)code);
                at += 3;
                continue;
            }

            plain.Append(piece[at]);
            at++;
        }

        return plain.ToString();
    }

    private static bool NeedsNoEncoding(char letter) => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' or '.' or '~';
}
