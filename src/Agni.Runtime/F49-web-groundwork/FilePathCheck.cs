namespace Agni.Runtime;

internal static class FilePathCheck
{
    private const int Longest = 1024;

    private const int LongestName = 255;

    private const string RefusedMarks = "<>\"|?*";

    private static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"];

    private static readonly string[] NumberedNames = ["COM", "LPT"];

    public static string? Problem(string text)
    {
        if (text.Length == 0)
        {
            return "it is empty";
        }

        if (text.Length > Longest)
        {
            return "it is longer than 1024 characters";
        }

        if (text[0] is '/' or '\\')
        {
            return "it starts with a slash, so it does not stay below the folder";
        }

        foreach (char letter in text)
        {
            if (char.IsControl(letter))
            {
                return "it holds a control character";
            }

            if (letter == ':')
            {
                return "it holds ':', which names a drive or a hidden stream";
            }

            if (RefusedMarks.Contains(letter, StringComparison.Ordinal))
            {
                return "it holds '" + letter + "', which Windows does not allow in a name";
            }
        }

        foreach (string name in text.Split('/', '\\'))
        {
            if (NameProblem(name) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? NameProblem(string name)
    {
        if (name.Length == 0)
        {
            return "it has two slashes together or ends with a slash";
        }

        if (name == "..")
        {
            return "it holds '..', which leaves the folder";
        }

        if (name.Length > LongestName)
        {
            return "a name in it is longer than 255 characters";
        }

        if (name[^1] is '.' or ' ')
        {
            return "a name in it ends with a dot or a space";
        }

        string stem = name.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase) || IsNumberedDevice(stem))
        {
            return "it holds the name " + stem + ", which Windows keeps for a device";
        }

        return null;
    }

    private static bool IsNumberedDevice(string stem) =>
        stem.Length == 4
        && NumberedNames.Contains(stem[..3], StringComparer.OrdinalIgnoreCase)
        && (stem[3] is >= '0' and <= '9' or '\u00B9' or '\u00B2' or '\u00B3');
}
