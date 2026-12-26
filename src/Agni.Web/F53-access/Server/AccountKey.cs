namespace Agni.Web.Access;

public static class AccountKey
{
    private const int Letters = 64;

    public static bool IsRight(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == Letters && text.All(char.IsAsciiHexDigit);
    }
}
