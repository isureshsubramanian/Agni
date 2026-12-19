using System.Text;

namespace Agni.Semantics;

internal static class NameSpelling
{
    public static string? LowerCaseWithUnderscores(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!char.IsAsciiLetterUpper(c))
            {
                text.Append(c);
                continue;
            }

            if (i > 0 && char.IsAsciiLetterUpper(name[i - 1]))
            {
                return null;
            }

            if (i > 0 && name[i - 1] != '_')
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    public static string? WithoutStrayUnderscores(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c == '_' && (text.Length == 0 || text[^1] == '_'))
            {
                continue;
            }

            text.Append(c);
        }

        while (text.Length > 0 && text[^1] == '_')
        {
            text.Length--;
        }

        if (text.Length == 0 || !char.IsAsciiLetter(text[0]))
        {
            return null;
        }

        return LowerCaseWithUnderscores(text.ToString());
    }
}
