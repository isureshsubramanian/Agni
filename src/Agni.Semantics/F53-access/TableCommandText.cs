using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agni.Diagnostics;

namespace Agni.Semantics;

internal static partial class TableCommandText
{
    [GeneratedRegex("""'(?:''|[^'])*'|"(?:""|[^"])*"|\[(?:\]\]|[^\]])*\]|@(?:owner|company|p[1-9][0-9]?)""", RegexOptions.CultureInvariant)]
    private static partial Regex SqlValues();

    internal static string Encode(TableCommand command, bool plain, IReadOnlyList<(TableRoute Route, OwnerSqlResult Result)> variants)
    {
        LinePosition start = command.File.Tree.File.GetPosition(command.Sql.Span.Start);
        ArrayBufferWriter<byte> bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("place");
            writer.WriteString("file", ShownPaths.Source(command.File.Tree.File.Path));
            writer.WriteNumber("line", start.Line);
            writer.WriteNumber("column", start.Column);
            writer.WriteEndObject();
            writer.WriteBoolean("plain", plain);
            writer.WriteStartArray("routes");
            foreach (IGrouping<OwnerSqlResult, TableRoute> same in variants.GroupBy(static variant => variant.Result, static variant => variant.Route))
            {
                OwnerSqlResult result = same.Key;
                writer.WriteStartObject();
                writer.WriteStartArray("routes");
                foreach (TableRoute route in same)
                {
                    writer.WriteStringValue(route.Shape);
                }

                writer.WriteEndArray();
                writer.WriteString("sql", Positional(result));
                writer.WriteStartArray("values");
                foreach (OwnerSqlValue value in result.Values)
                {
                    writer.WriteNumberValue(value.Kind switch
                    {
                        OwnerSqlValueKind.Owner => 0,
                        OwnerSqlValueKind.Company => -1,
                        _ => value.ArgumentNumber ?? throw new InvalidOperationException("A value of the command has no number."),
                    });
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    private static string Positional(OwnerSqlResult result)
    {
        string sql = result.Sql!;
        if (result.Values.Count == 0 || result.Values[0].Marker.StartsWith('$'))
        {
            return sql;
        }

        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < result.Values.Count; i++)
        {
            numbers.Add(result.Values[i].Marker, i + 1);
        }

        return SqlValues().Replace(sql, match => match.Value[0] == '@' && numbers.TryGetValue(match.Value, out int number)
            ? "@p" + number.ToString(CultureInfo.InvariantCulture)
            : match.Value);
    }
}
