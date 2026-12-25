namespace Agni.Runtime;

internal static class EmailCheck
{
    private const int Longest = 254;

    private const int LongestName = 64;

    private const string NameMarks = "!#$%&'*+/=?^_`{|}~-.";

    public static string? Problem(string text)
    {
        if (text.Length > Longest)
        {
            return "it is longer than 254 characters";
        }

        int at = text.IndexOf('@', StringComparison.Ordinal);
        if (at < 0 || at != text.LastIndexOf('@'))
        {
            return "it needs exactly one '@'";
        }

        string name = text[..at];
        if (name.Length == 0)
        {
            return "the part before '@' is empty";
        }

        if (name.Length > LongestName)
        {
            return "the part before '@' is longer than 64 characters";
        }

        if (name[0] == '.' || name[^1] == '.' || name.Contains("..", StringComparison.Ordinal))
        {
            return "the part before '@' starts or ends with a dot or has two dots together";
        }

        foreach (char letter in name)
        {
            if (!char.IsAsciiLetterOrDigit(letter) && !NameMarks.Contains(letter, StringComparison.Ordinal))
            {
                return "the part before '@' holds '" + letter + "', which an address does not use";
            }
        }

        return HostNameCheck.Problem(text[(at + 1)..]);
    }
}
