namespace Agni.Runtime;

internal static class HeaderValueCheck
{
    private const int Longest = 8192;

    public static string? Problem(string text)
    {
        if (text.Length > Longest)
        {
            return "it is longer than 8192 characters";
        }

        if (text.Length > 0 && (text[0] is ' ' or '\t' || text[^1] is ' ' or '\t'))
        {
            return "it starts or ends with a space or a tab";
        }

        foreach (char letter in text)
        {
            if (letter != '\t' && (letter < ' ' || letter > '~'))
            {
                return "it holds a character that is not a visible character from space to '~', or a tab";
            }
        }

        return null;
    }
}
