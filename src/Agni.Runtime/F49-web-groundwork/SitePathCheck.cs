namespace Agni.Runtime;

internal static class SitePathCheck
{
    private const int Longest = 2048;

    public static string? Problem(string text)
    {
        if (text.Length > Longest)
        {
            return "it is longer than 2048 characters";
        }

        if (text.Length == 0 || text[0] != '/')
        {
            return "it does not start with '/'";
        }

        if (text.Length > 1 && text[1] is '/' or '\\')
        {
            return "it starts with two slashes, which leads to another site";
        }

        return AddressPartCheck.Problem(text);
    }
}
