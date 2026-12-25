using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Agni.Web;

internal static class PercentText
{
    private static readonly UTF8Encoding s_strictText = new(false, true);

    public static bool TryDecode(string text, bool plusIsSpace, [NotNullWhen(true)] out string? decoded)
    {
        decoded = null;
        try
        {
            byte[] bytes = s_strictText.GetBytes(text);
            int count = 0;
            for (int at = 0; at < bytes.Length; at++)
            {
                byte letter = bytes[at];
                if (letter == '%')
                {
                    if (at + 2 >= bytes.Length || !char.IsAsciiHexDigit((char)bytes[at + 1]) || !char.IsAsciiHexDigit((char)bytes[at + 2]))
                    {
                        return false;
                    }

                    letter = (byte)((HexValue(bytes[at + 1]) << 4) | HexValue(bytes[at + 2]));
                    at += 2;
                }
                else if (letter == '+' && plusIsSpace)
                {
                    letter = (byte)' ';
                }

                bytes[count++] = letter;
            }

            if (bytes.AsSpan(0, count).Contains((byte)0))
            {
                return false;
            }

            decoded = s_strictText.GetString(bytes, 0, count);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static int HexValue(byte digit) => char.IsAsciiDigit((char)digit) ? digit - '0' : (digit | 0x20) - 'a' + 10;
}
