using System.Buffers.Text;

namespace AgniWeb.Front;

internal static class CookieAlphabet
{
    public const string HostPrefix = "__Host-";
    public const int MaxCookieBytes = 4_000;
    public const int MaxCookies = 50;
    public const int MaxHeaderBytes = 65_536;
    public static TimeSpan MaxLifetime { get; } = TimeSpan.FromDays(365);

    public static bool IsValidName(ReadOnlySpan<char> name)
    {
        if (name.Length <= HostPrefix.Length || !name.StartsWith(HostPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        return IsNameBody(name[HostPrefix.Length..]);
    }

    public static bool IsNameBody(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (!IsNameChar(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSafeValue(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!IsValueChar(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsNameChar(char character) =>
        character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

    public static bool IsValueChar(char character) =>
        IsNameChar(character) || character == '.';

    public static bool TryDecodeBase64Url(ReadOnlySpan<char> text, Span<byte> destination, out int bytesWritten)
    {
        bytesWritten = 0;
        if (text.IsEmpty || text.Length % 4 == 1)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (!IsNameChar(character))
            {
                return false;
            }
        }

        try
        {
            return Base64Url.TryDecodeFromChars(text, destination, out bytesWritten);
        }
        catch (FormatException)
        {
            bytesWritten = 0;
            return false;
        }
    }
}
