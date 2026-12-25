using System.Text;

namespace Agni.Web;

internal static class FileName
{
    private const int MostBytes = 255;

    internal static bool IsSafe(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MostBytes || Encoding.UTF8.GetByteCount(name) > MostBytes || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(['/', '\\', ':', '<', '>', '"', '|', '?', '*']) >= 0 || name.Any(char.IsControl))
        {
            return false;
        }

        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") &&
            !(stem.Length == 4 && stem[..3] is "COM" or "LPT" &&
              stem[3] is >= '0' and <= '9' or '¹' or '²' or '³') &&
            IsValidUnicode(name);
    }

    private static bool IsValidUnicode(string name)
    {
        for (int index = 0; index < name.Length; index++)
        {
            if (!char.IsSurrogate(name[index]))
            {
                continue;
            }

            if (index + 1 == name.Length || !char.IsSurrogatePair(name[index], name[index + 1]))
            {
                return false;
            }

            index++;
        }

        return true;
    }
}
