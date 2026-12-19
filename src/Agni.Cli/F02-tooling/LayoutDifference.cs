using System.Globalization;

namespace Agni.Cli;

public static class LayoutDifference
{
    public static string First(string path, string text, string formatted, bool byteOrderMark)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(formatted);
        string[] have = Lines(text);
        string[] want = Lines(formatted);
        int count = Math.Max(have.Length, want.Length);
        for (int i = 0; i < count; i++)
        {
            string? mine = i < have.Length ? have[i] : null;
            string? wanted = i < want.Length ? want[i] : null;
            if (string.Equals(mine, wanted, StringComparison.Ordinal))
            {
                continue;
            }

            string where = path + ":" + (i + 1).ToString(CultureInfo.InvariantCulture) + ": ";
            if (mine is not null && wanted is not null && string.Equals(mine.TrimEnd('\r'), wanted.TrimEnd('\r'), StringComparison.Ordinal))
            {
                return where + "this line ends differently from the others; the standard layout uses one kind of line ending.";
            }

            if (mine is not null && wanted is not null && string.Equals(mine.Trim(), wanted.Trim(), StringComparison.Ordinal))
            {
                return where + "the spaces at the start or end of this line differ from the standard layout:\n  file has:     " + Shown(mine) + "\n  layout wants: " + Shown(wanted);
            }

            return where + "first line that differs from the standard layout:\n  file has:     " + Shown(mine) + "\n  layout wants: " + Shown(wanted);
        }

        if (!text.EndsWith('\n') && formatted.EndsWith('\n'))
        {
            return path + ":" + have.Length.ToString(CultureInfo.InvariantCulture) + ": the last line needs a line break at its end.";
        }

        return byteOrderMark
            ? path + ":1: the file starts with a byte order mark, which the standard layout leaves out."
            : path + ": the file differs from the standard layout only in invisible characters.";
    }

    private static string[] Lines(string text)
    {
        string[] lines = text.Split('\n');
        return lines.Length > 1 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    private static string Shown(string? line)
    {
        if (line is null)
        {
            return "(the end of the file)";
        }

        string bare = line.TrimEnd('\r');
        return bare.Trim().Length == 0 ? "(an empty line)" : "'" + bare + "'";
    }
}
