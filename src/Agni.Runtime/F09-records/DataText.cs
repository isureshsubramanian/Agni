using System.Globalization;
using System.Text;

namespace Agni.Runtime;

public static class DataText
{
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var quoted = new StringBuilder(text.Length + 2);
        quoted.Append('"');
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '"':
                    quoted.Append("\\\"");
                    break;
                case '\\':
                    quoted.Append("\\\\");
                    break;
                case '\n':
                    quoted.Append("\\n");
                    break;
                case '\t':
                    quoted.Append("\\t");
                    break;
                case '{':
                    quoted.Append("\\{");
                    break;
                case '}':
                    quoted.Append("\\}");
                    break;
                default:
                    if (char.IsControl(c))
                    {
                        quoted.Append("\\u{").Append(((int)c).ToString("X", CultureInfo.InvariantCulture)).Append('}');
                    }
                    else
                    {
                        quoted.Append(c);
                    }

                    break;
            }
        }

        return quoted.Append('"').ToString();
    }

    public static string OneLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Any(char.IsControl))
        {
            return text;
        }

        var line = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            if (c == '\n')
            {
                line.Append("\\n");
            }
            else if (c == '\t')
            {
                line.Append("\\t");
            }
            else if (char.IsControl(c))
            {
                line.Append("\\u{").Append(((int)c).ToString("X", CultureInfo.InvariantCulture)).Append('}');
            }
            else
            {
                line.Append(c);
            }
        }

        return line.ToString();
    }
}
