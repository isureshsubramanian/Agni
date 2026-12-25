namespace Agni.Runtime;

internal static class AddressPartCheck
{
    private const string Marks = "-._~!$&'()*+,;=:@/?#%";

    public static string? Problem(string part)
    {
        for (int i = 0; i < part.Length; i++)
        {
            char letter = part[i];
            if (letter == '%')
            {
                if (i + 2 >= part.Length || !char.IsAsciiHexDigit(part[i + 1]) || !char.IsAsciiHexDigit(part[i + 2]))
                {
                    return "it holds '%' without two hex digits after it";
                }

                continue;
            }

            if (letter == '\\')
            {
                return "it holds '\\', which browsers read as '/'";
            }

            if (!char.IsAsciiLetterOrDigit(letter) && !Marks.Contains(letter, StringComparison.Ordinal))
            {
                return "it holds '" + letter + "', which must be written with % in an address";
            }
        }

        int end = part.IndexOfAny(['?', '#']);
        string path = end < 0 ? part : part[..end];
        string decoded = path
            .Replace("%2e", ".", StringComparison.OrdinalIgnoreCase)
            .Replace("%2f", "/", StringComparison.OrdinalIgnoreCase)
            .Replace("%5c", "/", StringComparison.OrdinalIgnoreCase);
        if (decoded.Split('/').Any(static segment => segment is "." or ".."))
        {
            return "it holds '.' or '..' as a part of the path";
        }

        return null;
    }
}
