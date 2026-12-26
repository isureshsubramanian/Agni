using System.Text;
using System.Text.Json;
using Agni.Semantics;

namespace Agni.SpecQuality;

public sealed record SheetTableLine(string Written, string Meaning);

public static class TableLineSheet
{
    public const string Field = "tableLines";

    public static IReadOnlyList<SheetTableLine> Lines(CheckedFile? file) =>
        file is null ? [] : [.. file.TableLines.OrderBy(static line => line.Span.Start).Select(static line => new SheetTableLine(line.Written, Meaning(line)))];

    public static string Meaning(CheckedTableLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Kind switch
        {
            TableLineKind.Shared => $"Every caller of a route reaches every row of {line.Table}.",
            TableLineKind.Through => $"A row of {line.Table} belongs to the owner of its {line.Parent} row, found by {line.Column} = {line.Parent}.{line.ParentColumn}.",
            _ => $"On a route, each person reaches only the rows of {line.Table} whose {line.Column} is their own"
                + Roles(" read every row", line.Read.Concat(line.Change)) + Roles(" change every row", line.Change) + ".",
        };
    }

    private static string Roles(string what, IEnumerable<CaseSymbol> roles)
    {
        string[] names = [.. roles.Select(static role => role.Name).Distinct(StringComparer.Ordinal)];
        return names.Length == 0 ? string.Empty : "; " + string.Join(", ", names) + (names.Length == 1 ? " may" : " may each") + what;
    }

    internal static void WriteText(StringBuilder text, IReadOnlyList<SheetTableLine> lines, string title = "Owned and shared tables")
    {
        if (lines.Count == 0)
        {
            return;
        }

        text.Append('\n').Append(title).Append(":\n");
        foreach (SheetTableLine line in lines)
        {
            text.Append("   ").Append(line.Written).Append('\n');
            text.Append("     ").Append(line.Meaning).Append('\n');
        }
    }

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SheetTableLine> lines, bool forBaseline, string field = Field)
    {
        if (lines.Count == 0 || forBaseline)
        {
            return;
        }

        writer.WriteStartArray(field);
        foreach (SheetTableLine line in lines)
        {
            writer.WriteStartObject();
            writer.WriteString("line", line.Written);
            writer.WriteString("meaning", line.Meaning);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
