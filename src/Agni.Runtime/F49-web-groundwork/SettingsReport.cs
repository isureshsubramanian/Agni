using System.Text;

namespace Agni.Runtime;

public static class SettingsReport
{
    public const string Heading = "the settings are missing or wrong";

    public const string Indent = "  ";

    public static string Format(SourceLocation location, string lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder(ProgramStop.Prefix).Append(Heading).Append(" at ").Append(location).Append('\n');
        foreach (string line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            text.Append(Indent).Append(DataText.OneLine(line)).Append('\n');
        }

        return text.ToString();
    }
}
