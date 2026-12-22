using System.Text.Json;

namespace Agni.Cli;

internal static class McpTools
{
    private sealed record Field(string Name, string Type, string Description, string? Option = null, bool Required = false);
    private sealed record Tool(string Name, string Description, Field[] Fields);

    private static readonly string[] LineTypes = ["integer", "string"];

    private static readonly Field File = new("file", "string", "Path to the .agni file.", Required: true);
    private static readonly Tool[] Tools =
    [
        new("check", "Check an Agni file for errors.", [File]),
        new("verify", "Verify the promises in an Agni file.",
            [File, new("bounded", "integer", "Loop and recursion bound from 1 to 1,000.", "--bounded"),
                new("no_cache", "boolean", "Bypass the proof cache.", "--no-cache")]),
        new("test", "Run the tests in an Agni file.",
            [File, new("generated", "boolean", "Run generated tests.", "--generated"),
                new("seed", "integer", "Unsigned random seed for generated tests.", "--seed")]),
        new("explain", "Explain verification results at a line in an Agni file.",
            [File, new("line", "integer", "One-based source line.", Required: true)]),
        new("audit", "List promises waiting for re-review.", [File]),
        new("edit", "Apply an agni edit instruction subject to the approval lock. Supply an edit name and its fields, or the whole instruction object.",
            [File, new("edit", "string", "Instruction name, such as replace-body or remove-line."),
                new("fn", "string", "Function or lemma name.", "--fn"),
                new("loop", "integer", "One-based loop number.", "--loop"),
                new("line", "integer or string", "Clause line number or exact text.", "--line"),
                new("text", "string", "New clause, body or declaration.", "--text"),
                new("name", "string", "Local name to rename.", "--name"),
                new("to", "string", "New local name.", "--to"),
                new("after", "string", "Insert after this function or lemma.", "--after"),
                new("instruction", "object", "Whole agni edit instruction with an edit name and its fields.", "--instruction"),
                new("dry_run", "boolean", "Show the diff without writing the file.", "--dry-run")]),
    ];

    public static object List() => new
    {
        tools = Tools.Select(tool => new
        {
            name = tool.Name,
            description = tool.Description,
            inputSchema = new
            {
                type = "object",
                properties = tool.Fields.ToDictionary(field => field.Name, field => new
                {
                    type = field.Type == "integer or string" ? (object)LineTypes : field.Type,
                    description = field.Description,
                }, StringComparer.Ordinal),
                required = tool.Fields.Where(field => field.Required).Select(field => field.Name),
                additionalProperties = false,
            },
        }),
    };

    public static string[]? Arguments(JsonElement parameters)
    {
        if (McpServer.Property(parameters, "name") is not { ValueKind: JsonValueKind.String } name
            || Tools.FirstOrDefault(tool => tool.Name == name.GetString()) is not { } tool
            || McpServer.Property(parameters, "arguments") is not { ValueKind: JsonValueKind.Object } arguments)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty argument in arguments.EnumerateObject())
        {
            Field? field = tool.Fields.FirstOrDefault(field => field.Name == argument.Name);
            if (field is null || !seen.Add(field.Name) || !Matches(field.Type, argument.Value))
            {
                return null;
            }
        }

        if (tool.Fields.Any(field => field.Required && !seen.Contains(field.Name)))
        {
            return null;
        }

        string file = arguments.GetProperty("file").GetString()!;
        if (string.IsNullOrWhiteSpace(file) || file.StartsWith('-'))
        {
            return null;
        }

        var args = new List<string> { tool.Name, "--json" };
        args.Add(tool.Name == "explain" ? file + ":" + arguments.GetProperty("line").GetRawText() : file);
        if (arguments.TryGetProperty("edit", out JsonElement edit))
        {
            if (edit.GetString() is not { Length: > 0 } editName || editName.StartsWith('-'))
            {
                return null;
            }

            args.Add(editName);
        }

        foreach (Field field in tool.Fields)
        {
            if (field.Option is not { } option || !arguments.TryGetProperty(field.Name, out JsonElement value)
                || value.ValueKind == JsonValueKind.False)
            {
                continue;
            }

            args.Add(option);
            if (value.ValueKind != JsonValueKind.True)
            {
                string operand = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
                if (operand.StartsWith("--", StringComparison.Ordinal))
                {
                    return null;
                }

                args.Add(operand);
            }
        }

        return [.. args];
    }

    private static bool Matches(string type, JsonElement value) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "object" => value.ValueKind == JsonValueKind.Object,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && (value.TryGetInt64(out _) || value.TryGetUInt64(out _)),
        "integer or string" => value.ValueKind == JsonValueKind.String || Matches("integer", value),
        _ => false,
    };
}
