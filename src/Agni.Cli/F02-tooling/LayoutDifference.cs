using System.Globalization;

namespace Agni.Cli;

public static class LayoutDifference
{
    public static string First(string path, string text, string formatted, bool byteOrderMark)
        => Find(path, text, formatted, byteOrderMark).Text;

    internal sealed record Difference(string File, int? Line, string? FileHas, string? LayoutWants, string Text);

    internal static Difference Find(string path, string text, string formatted, bool byteOrderMark)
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

            string where = Location(path, i + 1);
            if (mine is not null && wanted is not null && string.Equals(mine.TrimEnd('\r'), wanted.TrimEnd('\r'), StringComparison.Ordinal))
            {
                return new(path, i + 1, mine, wanted, where + "this line ends differently from the others; the standard layout uses one kind of line ending.");
            }

            string summary = mine is not null && wanted is not null && string.Equals(mine.Trim(), wanted.Trim(), StringComparison.Ordinal)
                ? "the spaces at the start or end of this line differ from the standard layout:"
                : "first line that differs from the standard layout:";
            return new(path, i + 1, mine, wanted, where + summary + "\n  file has:     " + Shown(mine) + "\n  layout wants: " + Shown(wanted));
        }

        if (!text.EndsWith('\n') && formatted.EndsWith('\n'))
        {
            return new(path, have.Length, have[^1], want[^1] + "\n", Location(path, have.Length) + "the last line needs a line break at its end.");
        }

        return byteOrderMark
            ? new(path, 1, "\uFEFF" + have[0], want[0], Location(path, 1) + "the file starts with a byte order mark, which the standard layout leaves out.")
            : new(path, null, null, null, path + ": the file differs from the standard layout only in invisible characters.");
    }

    private static string Location(string path, int line) =>
        path + ":" + line.ToString(CultureInfo.InvariantCulture) + ": ";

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
