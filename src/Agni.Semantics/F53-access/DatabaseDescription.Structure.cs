using System.Text.Json;

namespace Agni.Semantics;

public sealed partial record DatabaseDescription
{
    private const string TablesKey = "tables";
    private const string ForeignKeysKey = "foreignKeys";

    public OwnerDatabaseStructure? Structure { get; init; }

    private static bool HasStructure(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && (root.TryGetProperty(TablesKey, out _) || root.TryGetProperty(ForeignKeysKey, out _));

    private static OwnerDatabaseStructure ReadStructure(Dictionary<string, JsonElement> root)
    {
        List<OwnerTable> tables = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in ReadArray(root[TablesKey], TablesKey))
        {
            Dictionary<string, JsonElement> table = ReadObject(item, "table entry", "name", "view", "columns");
            string name = ReadString(table["name"], "name");
            if (!names.Add(name))
            {
                throw new DescriptionProblem("Keep each table only once.");
            }

            List<DescribedColumn> columns = [];
            foreach (JsonElement field in ReadArray(table["columns"], "columns"))
            {
                Dictionary<string, JsonElement> column = ReadObject(field, "column entry", "name", "type", "mayBeEmpty");
                columns.Add(new DescribedColumn(ReadString(column["name"], "name"), ReadString(column["type"], "type"), ReadBoolean(column["mayBeEmpty"], "mayBeEmpty")));
            }

            tables.Add(new OwnerTable(name, columns, ReadBoolean(table["view"], "view")));
        }

        List<OwnerForeignKey> keys = [];
        foreach (JsonElement item in ReadArray(root[ForeignKeysKey], ForeignKeysKey))
        {
            Dictionary<string, JsonElement> key = ReadObject(item, "foreign key entry", "table", "columns", "parent", "parentColumns");
            keys.Add(new OwnerForeignKey(ReadString(key["table"], "table"), ReadTexts(key["columns"], "columns"),
                ReadString(key["parent"], "parent"), ReadTexts(key["parentColumns"], "parentColumns")));
        }

        return new OwnerDatabaseStructure(tables, keys);
    }

    private static string[] ReadTexts(JsonElement element, string name)
    {
        List<string> texts = [];
        foreach (JsonElement item in ReadArray(element, name))
        {
            texts.Add(ReadString(item, name));
        }

        return [.. texts];
    }

    private void WriteStructure(Utf8JsonWriter writer)
    {
        if (Structure is not { } structure)
        {
            return;
        }

        writer.WriteStartArray(TablesKey);
        foreach (OwnerTable table in structure.Tables.OrderBy(static table => table.Name, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", table.Name);
            writer.WriteBoolean("view", table.View);
            writer.WriteStartArray("columns");
            foreach (DescribedColumn column in table.Fields)
            {
                writer.WriteStartObject();
                writer.WriteString("name", column.Name);
                writer.WriteString("type", column.Type);
                writer.WriteBoolean("mayBeEmpty", column.MayBeEmpty);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray(ForeignKeysKey);
        foreach (OwnerForeignKey key in structure.ForeignKeys
            .OrderBy(static key => key.Table, StringComparer.Ordinal)
            .ThenBy(static key => key.Parent, StringComparer.Ordinal)
            .ThenBy(static key => string.Join(",", key.Columns), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("table", key.Table);
            WriteTexts(writer, "columns", key.Columns);
            writer.WriteString("parent", key.Parent);
            WriteTexts(writer, "parentColumns", key.ParentColumns);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteTexts(Utf8JsonWriter writer, string name, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(name);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }
}
