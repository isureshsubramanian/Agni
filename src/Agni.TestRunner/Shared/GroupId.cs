namespace Agni.TestRunner;

public static class GroupId
{
    public static bool IsValid(string? text)
    {
        if (text is null || text.Length < 4 || (text[0] != 'F' && text[0] != 'P'))
        {
            return false;
        }

        int index = 1;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            index++;
        }

        int digits = index - 1;
        if (digits is < 1 or > 2 || index >= text.Length || text[index] != '-')
        {
            return false;
        }

        bool previousWasDash = true;
        for (index++; index < text.Length; index++)
        {
            char c = text[index];
            if (c == '-')
            {
                if (previousWasDash)
                {
                    return false;
                }

                previousWasDash = true;
            }
            else if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            {
                previousWasDash = false;
            }
            else
            {
                return false;
            }
        }

        return !previousWasDash;
    }

    public static string? FromPath(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        string[] parts = filePath.Split('/', '\\');
        for (int i = parts.Length - 2; i >= 0; i--)
        {
            if (IsValid(parts[i]))
            {
                return parts[i];
            }
        }

        return null;
    }

    public static bool Matches(string groupId, string selector)
    {
        ArgumentNullException.ThrowIfNull(groupId);
        ArgumentNullException.ThrowIfNull(selector);
        if (string.Equals(groupId, selector, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int dash = groupId.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && string.Equals(groupId[..dash], selector, StringComparison.OrdinalIgnoreCase);
    }
}
