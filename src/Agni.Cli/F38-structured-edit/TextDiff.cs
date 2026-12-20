using System.Globalization;
using System.Text;

namespace Agni.Cli;

internal static class TextDiff
{
    private const int Context = 3;

    public static string Unified(string path, string before, string after)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        string[] a = Lines(before);
        string[] b = Lines(after);
        List<(char Mark, string Line)> script = Script(a, b);
        if (script.All(s => s.Mark == ' '))
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        text.Append("--- ").Append(path).Append('\n');
        text.Append("+++ ").Append(path).Append(" (edited)\n");
        int index = 0;
        while (index < script.Count)
        {
            int change = script.FindIndex(index, s => s.Mark != ' ');
            if (change < 0)
            {
                break;
            }

            int start = Math.Max(index, change - Context);
            int end = change;
            int quiet = 0;
            while (end < script.Count && quiet <= 2 * Context)
            {
                quiet = script[end].Mark == ' ' ? quiet + 1 : 0;
                end++;
            }

            end = Math.Min(script.Count, end - Math.Max(0, quiet - Context));
            (int oldStart, int newStart) = Position(script, start);
            int oldCount = script.Skip(start).Take(end - start).Count(s => s.Mark != '+');
            int newCount = script.Skip(start).Take(end - start).Count(s => s.Mark != '-');
            text.Append(CultureInfo.InvariantCulture, $"@@ -{Range(oldStart, oldCount)} +{Range(newStart, newCount)} @@\n");
            for (int i = start; i < end; i++)
            {
                (char mark, string line) = script[i];
                text.Append(mark).Append(line);
                if (!line.EndsWith('\n'))
                {
                    text.Append('\n').Append(line.EndsWith('\r') ? "\\ CR line ending\n" : "\\ No newline at end of file\n");
                }

                if (line.StartsWith('\uFEFF'))
                {
                    text.Append("\\ UTF-8 byte order mark\n");
                }
            }

            index = end;
        }

        return text.ToString();
    }

    private static string Range(int start, int count) =>
        count == 1 ? start.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{(count == 0 ? start - 1 : start)},{count}");

    private static (int Old, int New) Position(List<(char Mark, string Line)> script, int upTo)
    {
        int oldLine = 1, newLine = 1;
        for (int i = 0; i < upTo; i++)
        {
            if (script[i].Mark != '+')
            {
                oldLine++;
            }

            if (script[i].Mark != '-')
            {
                newLine++;
            }
        }

        return (oldLine, newLine);
    }

    private static string[] Lines(string text)
    {
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\r'))
            {
                continue;
            }

            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            lines.Add(text[start..(i + 1)]);
            start = i + 1;
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return [.. lines];
    }

    private static List<(char Mark, string Line)> Script(string[] a, string[] b)
    {
        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)])
        {
            suffix++;
        }

        var script = new List<(char Mark, string Line)>();
        script.AddRange(a.Take(prefix).Select(l => (' ', l)));
        string[] oldMiddle = a[prefix..(a.Length - suffix)];
        string[] newMiddle = b[prefix..(b.Length - suffix)];
        if ((long)oldMiddle.Length * newMiddle.Length > 4_000_000)
        {
            script.AddRange(oldMiddle.Select(l => ('-', l)));
            script.AddRange(newMiddle.Select(l => ('+', l)));
        }
        else
        {
            script.AddRange(Middle(oldMiddle, newMiddle));
        }

        script.AddRange(a.Skip(a.Length - suffix).Select(l => (' ', l)));
        return script;
    }

    private static List<(char Mark, string Line)> Middle(string[] a, string[] b)
    {
        int[,] common = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
        {
            for (int j = b.Length - 1; j >= 0; j--)
            {
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var script = new List<(char Mark, string Line)>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                script.Add((' ', a[x]));
                x++;
                y++;
            }
            else if (x < a.Length && (y == b.Length || common[x + 1, y] >= common[x, y + 1]))
            {
                script.Add(('-', a[x]));
                x++;
            }
            else
            {
                script.Add(('+', b[y]));
                y++;
            }
        }

        return script;
    }
}
