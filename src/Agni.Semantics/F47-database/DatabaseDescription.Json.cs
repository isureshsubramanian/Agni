using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Agni.Semantics;

public sealed partial record DatabaseDescription
{
    public static (DatabaseDescription? Description, string? Problem) Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            bool structured = HasStructure(document.RootElement);
            Dictionary<string, JsonElement> root = structured
                ? ReadObject(document.RootElement, "file", "kind", "changeRecord", "commands", TablesKey, ForeignKeysKey)
                : ReadObject(document.RootElement, "file", "kind", "changeRecord", "commands");
            DatabaseEngine engine = ReadString(root["kind"], "kind") switch
            {
                "sqlite" => DatabaseEngine.Sqlite,
                "postgresql" => DatabaseEngine.Postgres,
                "sqlserver" => DatabaseEngine.SqlServer,
                _ => throw new DescriptionProblem("Set kind to sqlite, postgresql or sqlserver."),
            };
            bool changeRecord = ReadBoolean(root["changeRecord"], "changeRecord");
            List<DescribedCommand> commands = [];
            HashSet<(SqlUse Use, string Written)> seen = [];
            foreach (JsonElement item in ReadArray(root["commands"], "commands"))
            {
                DescribedCommand command = ReadCommand(item);
                if (!seen.Add((command.Use, command.Written)))
                {
                    throw new DescriptionProblem("Keep each command and use only once.");
                }

                commands.Add(command);
            }

            return (new DatabaseDescription(engine, changeRecord, commands) { Structure = structured ? ReadStructure(root) : null }, null);
        }
        catch (DescriptionProblem problem)
        {
            return (null, problem.Message);
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException or ArgumentException)
        {
            return (null, "Fix the invalid JSON in the database description.");
        }
    }

    public string ToText()
    {
        ArrayBufferWriter<byte> bytes = new();
        using (Utf8JsonWriter writer = new(bytes, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", Engine switch
            {
                DatabaseEngine.Sqlite => "sqlite",
                DatabaseEngine.Postgres => "postgresql",
                DatabaseEngine.SqlServer => "sqlserver",
                _ => throw new InvalidOperationException("Choose a supported database kind."),
            });
            writer.WriteBoolean("changeRecord", HasChangeRecord);
            writer.WriteStartArray("commands");
            foreach (DescribedCommand command in Commands.OrderBy(static command => UseText(command.Use), StringComparer.Ordinal).ThenBy(static command => command.Written, StringComparer.Ordinal))
            {
                WriteCommand(writer, command);
            }

            writer.WriteEndArray();
            WriteStructure(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(bytes.WrittenSpan) + "\n";
    }

    private static DescribedCommand ReadCommand(JsonElement item)
    {
        Dictionary<string, JsonElement> command = ReadObject(item, "command entry", "use", "command", "sent", "values", "columns");
        SqlUse use = ReadString(command["use"], "use") switch
        {
            "read" => SqlUse.Read,
            "change" => SqlUse.Change,
            _ => throw new DescriptionProblem("Set use to read or change."),
        };
        string written = ReadString(command["command"], "command");
        string sent = ReadString(command["sent"], "sent");
        List<string> values = [];
        foreach (JsonElement value in ReadArray(command["values"], "values"))
        {
            values.Add(ReadString(value, "value type"));
        }

        List<DescribedColumn> columns = [];
        foreach (JsonElement itemColumn in ReadArray(command["columns"], "columns"))
        {
            Dictionary<string, JsonElement> column = ReadObject(itemColumn, "column entry", "name", "type", "mayBeEmpty");
            columns.Add(new DescribedColumn(ReadString(column["name"], "name"), ReadString(column["type"], "type"),
                ReadBoolean(column["mayBeEmpty"], "mayBeEmpty")));
        }

        return new DescribedCommand(written, use, values, columns) { Sent = sent };
    }

    private static string UseText(SqlUse use) => use switch
    {
        SqlUse.Read => "read",
        SqlUse.Change => "change",
        _ => throw new InvalidOperationException("Choose read or change for the command use."),
    };

    private static void WriteCommand(Utf8JsonWriter writer, DescribedCommand command)
    {
        writer.WriteStartObject();
        writer.WriteString("use", UseText(command.Use));
        writer.WriteString("command", command.Written);
        writer.WriteString("sent", command.Sent);
        writer.WriteStartArray("values");
        foreach (string value in command.Values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("columns");
        foreach (DescribedColumn column in command.Columns)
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

    private static Dictionary<string, JsonElement> ReadObject(JsonElement element, string section, params string[] required)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new DescriptionProblem($"Write the {section} as an object.");
        }

        Dictionary<string, JsonElement> properties = new(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!required.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new DescriptionProblem($"Remove the unknown key from the {section}.");
            }

            if (!properties.TryAdd(property.Name, property.Value))
            {
                throw new DescriptionProblem($"Keep each key in the {section} only once.");
            }
        }

        foreach (string key in required)
        {
            if (!properties.ContainsKey(key))
            {
                throw new DescriptionProblem($"Add the missing {key} key.");
            }
        }

        return properties;
    }

    private static JsonElement.ArrayEnumerator ReadArray(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : throw new DescriptionProblem($"Write {name} as a list.");

    private static string ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : throw new DescriptionProblem($"Write {name} as text.");

    private static bool ReadBoolean(JsonElement element, string name) =>
        element.ValueKind is JsonValueKind.True or JsonValueKind.False ? element.GetBoolean() : throw new DescriptionProblem($"Write {name} as true or false.");

    private sealed class DescriptionProblem(string message) : Exception(message);
}
