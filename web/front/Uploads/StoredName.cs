using System.Security.Cryptography;
using System.Text;

namespace AgniWeb.Front;

internal static class StoredName
{
    private const int NameLength = 32;

    internal static string Create() =>
        RandomNumberGenerator.GetHexString(NameLength, lowercase: true);

    internal static bool Valid(string? name)
    {
        if (name is null || name.Length != NameLength)
        {
            return false;
        }

        foreach (char value in name)
        {
            if (!char.IsAsciiHexDigitLower(value))
            {
                return false;
            }
        }

        return true;
    }

    internal static string? Place(string storageRoot, string webRoot, string name)
    {
        if (!Valid(name) || !Acceptable(storageRoot) || !Acceptable(webRoot))
        {
            return null;
        }

        try
        {
            string storage = Path.GetFullPath(storageRoot);
            string storageKey = Key(storage);
            string webKey = Key(Path.GetFullPath(webRoot));

            bool intersects =
                storageKey.StartsWith(webKey, StringComparison.OrdinalIgnoreCase) ||
                webKey.StartsWith(storageKey, StringComparison.OrdinalIgnoreCase);

            return intersects ? null : Path.Join(storage, name);
        }
        catch (Exception error) when (error is ArgumentException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool Acceptable(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) ||
            root.Contains('\0') || !Path.IsPathFullyQualified(root))
        {
            return false;
        }

        return !OperatingSystem.IsWindows() || AcceptableOnWindows(root.Replace('/', '\\'));
    }

    private static bool AcceptableOnWindows(string root)
    {
        if (root.Contains('~') || root.Contains('?') || root.LastIndexOf(':') > 1 ||
            root.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string part in root.Split('\\'))
        {
            if (part is not ("." or "..") && (part.EndsWith('.') || part.EndsWith(' ')))
            {
                return false;
            }
        }

        return true;
    }

    private static string Key(string fullPath) =>
        Path.TrimEndingDirectorySeparator(fullPath).Normalize(NormalizationForm.FormC)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
}
