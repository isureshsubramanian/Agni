using System.Buffers;
using System.Buffers.Text;
using System.Globalization;

namespace Agni.Runtime;

internal static class JsonText
{
    public const int DeepestLevel = 32;

    public const int MostFields = 200;

    private const int CodeLength = 6;

    private const int LongestShownName = 64;

    private static readonly SearchValues<char> Suspects = SearchValues.Create(
        [.. Enumerable.Range(0xFDD0, 32).Select(static x => (char)x), '\uFFFE', '\uFFFF', .. Enumerable.Range(0xD800, 0x800).Select(static x => (char)x)]);

    private static readonly SearchValues<char> SuspectsAndCodes = SearchValues.Create(
        [.. Enumerable.Range(0xFDD0, 32).Select(static x => (char)x), '\uFFFE', '\uFFFF', .. Enumerable.Range(0xD800, 0x800).Select(static x => (char)x), '\\']);

    private static readonly SearchValues<byte> PlainNumber = SearchValues.Create("-0123456789"u8);

    public static bool IsShown(string name) =>
        name.Length is > 0 and <= LongestShownName && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public static (int At, string Problem)? Forbidden(ReadOnlySpan<char> text, bool coded)
    {
        int at = 0;
        while (true)
        {
            int step = text[at..].IndexOfAny(coded ? SuspectsAndCodes : Suspects);
            if (step < 0)
            {
                return null;
            }

            at += step;
            char found = text[at];
            if (found == '\\')
            {
                int length = CodedLength(text, at, out string? problem);
                if (problem is not null)
                {
                    return (at, problem);
                }

                at = Math.Min(at + length, text.Length);
                continue;
            }

            if (!char.IsSurrogate(found))
            {
                return (at, JsonMessages.Reserved);
            }

            if (!char.IsHighSurrogate(found) || at + 1 >= text.Length || !char.IsLowSurrogate(text[at + 1]))
            {
                return (at, JsonMessages.HalfCharacter);
            }

            if (IsReserved(char.ConvertToUtf32(found, text[at + 1])))
            {
                return (at, JsonMessages.Reserved);
            }

            at += 2;
        }
    }

    private static int CodedLength(ReadOnlySpan<char> text, int at, out string? problem)
    {
        problem = null;
        if (Coded(text, at) is not { } code)
        {
            return 2;
        }

        if (!char.IsSurrogate((char)code))
        {
            problem = IsReserved(code) ? JsonMessages.Reserved : null;
            return CodeLength;
        }

        if (!char.IsHighSurrogate((char)code) || Coded(text, at + CodeLength) is not { } low || !char.IsLowSurrogate((char)low))
        {
            problem = JsonMessages.HalfCharacter;
            return CodeLength;
        }

        problem = IsReserved(char.ConvertToUtf32((char)code, (char)low)) ? JsonMessages.Reserved : null;
        return 2 * CodeLength;
    }

    private static int? Coded(ReadOnlySpan<char> text, int at) =>
        at + CodeLength <= text.Length && text[at] == '\\' && text[at + 1] == 'u'
        && ushort.TryParse(text.Slice(at + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code)
            ? code
            : null;

    private static bool IsReserved(int code) => code is >= 0xFDD0 and <= 0xFDEF || (code & 0xFFFE) == 0xFFFE;

    public static string Spot(ReadOnlySpan<char> text, int at)
    {
        ReadOnlySpan<char> before = text[..at];
        int start = before.LastIndexOf('\n') + 1;
        return Spot(before.Count('\n'), Characters(before[start..]));
    }

    public static string Spot(ReadOnlySpan<byte> bytes, long line, long offset)
    {
        int start = 0;
        for (long i = 0; i < line; i++)
        {
            start += bytes[start..].IndexOf((byte)'\n') + 1;
        }

        int length = (int)Math.Min(offset, bytes.Length - start);
        int column = 0;
        foreach (byte one in bytes.Slice(start, length))
        {
            column += (one & 0xC0) == 0x80 ? 0 : 1;
        }

        return Spot(line, column);
    }

    private static string Spot(long line, int column) => string.Create(CultureInfo.InvariantCulture, $"line {line + 1}, column {column + 1}");

    private static int Characters(ReadOnlySpan<char> text)
    {
        int count = 0;
        foreach (char one in text)
        {
            count += char.IsLowSurrogate(one) ? 0 : 1;
        }

        return count;
    }

    public static bool TryWhole(ReadOnlySpan<byte> written, out long value) =>
        Utf8Parser.TryParse(written, out value, out int used) && used == written.Length;

    public static bool IsPlain(ReadOnlySpan<byte> written) => !written.ContainsAnyExcept(PlainNumber);
}
