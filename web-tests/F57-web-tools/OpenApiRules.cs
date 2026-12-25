using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agni.Web.Tests.Tools;

internal static partial class OpenApiRules
{
    private static readonly string[] RootKeys = ["openapi", "info", "jsonSchemaDialect", "servers", "paths", "webhooks", "components", "security", "tags", "externalDocs"];

    private static readonly string[] PathItemKeys = ["$ref", "summary", "description", "get", "put", "post", "delete", "options", "head", "patch", "trace", "servers", "parameters"];

    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    private static readonly string[] OperationKeys = ["tags", "summary", "description", "externalDocs", "operationId", "parameters", "requestBody", "responses", "callbacks", "deprecated", "security", "servers"];

    private static readonly string[] ParameterKeys = ["name", "in", "description", "required", "deprecated", "allowEmptyValue", "style", "explode", "allowReserved", "schema", "example", "examples", "content"];

    private static readonly string[] Places = ["query", "header", "path", "cookie"];

    private static readonly string[] SchemaTypes = ["null", "boolean", "object", "array", "number", "string", "integer"];

    [GeneratedRegex("^3\\.1\\.[0-9]+$")]
    private static partial Regex Version();

    [GeneratedRegex("^([1-5]([0-9][0-9]|XX)|default)$")]
    private static partial Regex Status();

    [GeneratedRegex("^[a-zA-Z0-9.\\-_]+$")]
    private static partial Regex ComponentName();

    [GeneratedRegex("^[a-z]+/([a-z0-9.+\\-]+|\\*)$")]
    private static partial Regex Media();

    [GeneratedRegex("\\{([^{}]+)\\}")]
    private static partial Regex Template();

    public static IReadOnlyList<string> Problems(JsonNode? root)
    {
        var problems = new List<string>();
        if (root is not JsonObject document)
        {
            return ["the document is not an object"];
        }

        Keys(document, RootKeys, "the document", problems);
        if (Text(document["openapi"]) is not { } version || !Version().IsMatch(version))
        {
            problems.Add("openapi must be a 3.1 version text");
        }

        if (document["info"] is not JsonObject info || Text(info["title"]) is null || Text(info["version"]) is null)
        {
            problems.Add("info needs the texts title and version");
        }

        if (document["paths"] is null && document["components"] is null && document["webhooks"] is null)
        {
            problems.Add("the document needs paths, components or webhooks");
        }

        JsonObject schemas = document["components"]?["schemas"] as JsonObject ?? [];
        foreach ((string name, JsonNode? schema) in schemas)
        {
            if (!ComponentName().IsMatch(name))
            {
                problems.Add("the schema name " + name + " has characters a component name may not have");
            }

            Schema(schema, "components.schemas." + name, schemas, problems);
        }

        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string path, JsonNode? node) in document["paths"] as JsonObject ?? [])
        {
            if (!path.StartsWith('/'))
            {
                problems.Add("the path " + path + " does not start with /");
            }

            if (!shapes.Add(Template().Replace(path, "{}")))
            {
                problems.Add("the path " + path + " has the same shape as another path");
            }

            if (node is not JsonObject item)
            {
                problems.Add("the path " + path + " is not an object");
                continue;
            }

            Keys(item, PathItemKeys, path, problems);
            string[] names = [.. Template().Matches(path).Select(static match => match.Groups[1].Value)];
            foreach (string method in Methods)
            {
                if (item[method] is JsonObject operation)
                {
                    Operation(operation, path + " " + method, names, schemas, operationIds, problems);
                }
                else if (item[method] is not null)
                {
                    problems.Add(path + " " + method + " is not an object");
                }
            }
        }

        return problems;
    }

    private static void Operation(JsonObject operation, string where, string[] names, JsonObject schemas, HashSet<string> operationIds, List<string> problems)
    {
        Keys(operation, OperationKeys, where, problems);
        if (Text(operation["operationId"]) is { } id && !operationIds.Add(id))
        {
            problems.Add(where + ": the operationId " + id + " is used twice");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var filled = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in operation["parameters"] as JsonArray ?? [])
        {
            if (node is not JsonObject parameter)
            {
                problems.Add(where + ": a parameter is not an object");
                continue;
            }

            Keys(parameter, ParameterKeys, where + " parameter", problems);
            string name = Text(parameter["name"]) ?? string.Empty;
            string place = Text(parameter["in"]) ?? string.Empty;
            if (name.Length == 0 || !Places.Contains(place))
            {
                problems.Add(where + ": a parameter needs a name and an in of query, header, path or cookie");
            }

            if (!seen.Add(place + " " + (place == "header" ? name.ToUpperInvariant() : name)))
            {
                problems.Add(where + ": the parameter " + name + " stands twice");
            }

            if (place == "path")
            {
                filled.Add(name);
                if (parameter["required"] is not JsonValue required || !required.TryGetValue(out bool yes) || !yes)
                {
                    problems.Add(where + ": the path parameter " + name + " must be required");
                }

                if (!names.Contains(name))
                {
                    problems.Add(where + ": the path parameter " + name + " is not in the path");
                }
            }

            if ((parameter["schema"] is null) == (parameter["content"] is null))
            {
                problems.Add(where + ": the parameter " + name + " needs exactly one of schema and content");
            }

            Schema(parameter["schema"], where + " parameter " + name, schemas, problems);
        }

        foreach (string name in names.Where(name => !filled.Contains(name)))
        {
            problems.Add(where + ": the path value " + name + " has no path parameter");
        }

        if (operation["requestBody"] is { } body)
        {
            Content(body["content"], where + " requestBody", schemas, problems, required: true);
        }

        if (operation["responses"] is not JsonObject responses || responses.Count == 0)
        {
            problems.Add(where + ": responses must be an object with at least one answer");
            return;
        }

        foreach ((string status, JsonNode? response) in responses)
        {
            if (!Status().IsMatch(status))
            {
                problems.Add(where + ": " + status + " is not a status code");
            }

            if (Text(response?["description"]) is null)
            {
                problems.Add(where + " " + status + ": a response needs a description");
            }

            if (response?["content"] is { } content)
            {
                Content(content, where + " " + status, schemas, problems, required: false);
            }

            foreach ((string header, JsonNode? value) in response?["headers"] as JsonObject ?? [])
            {
                Schema(value?["schema"], where + " " + status + " header " + header, schemas, problems);
            }
        }

        if (operation["security"] is { } security && (security is not JsonArray list || list.Any(static item => item is not JsonObject)))
        {
            problems.Add(where + ": security must be a list of objects");
        }
    }

    private static void Content(JsonNode? node, string where, JsonObject schemas, List<string> problems, bool required)
    {
        if (node is not JsonObject content || (required && content.Count == 0))
        {
            problems.Add(where + ": content must be an object of media types");
            return;
        }

        foreach ((string media, JsonNode? value) in content)
        {
            if (!Media().IsMatch(media))
            {
                problems.Add(where + ": " + media + " is not a media type");
            }

            Schema(value?["schema"], where + " " + media, schemas, problems);
        }
    }

    private static void Schema(JsonNode? node, string where, JsonObject schemas, List<string> problems)
    {
        if (node is null)
        {
            return;
        }

        if (node is not JsonObject schema)
        {
            if (node is not JsonValue value || !value.TryGetValue(out bool _))
            {
                problems.Add(where + ": a schema is an object or a boolean");
            }

            return;
        }

        if (Text(schema["$ref"]) is { } reference)
        {
            const string Prefix = "#/components/schemas/";
            if (!reference.StartsWith(Prefix, StringComparison.Ordinal) || schemas[reference[Prefix.Length..]] is null)
            {
                problems.Add(where + ": the $ref " + reference + " finds no schema");
            }
        }

        switch (schema["type"])
        {
            case null:
                break;
            case JsonArray types when types.All(type => Text(type) is { } t && SchemaTypes.Contains(t)):
                break;
            case JsonValue type when Text(type) is { } t && SchemaTypes.Contains(t):
                break;
            default:
                problems.Add(where + ": type must be one of the JSON Schema types");
                break;
        }

        foreach (string key in new[] { "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf" })
        {
            if (schema[key] is { } number && number.GetValueKind() != System.Text.Json.JsonValueKind.Number)
            {
                problems.Add(where + ": " + key + " must be a number");
            }
        }

        foreach (string key in new[] { "minLength", "maxLength", "minItems", "maxItems", "minProperties", "maxProperties" })
        {
            if (schema[key] is { } count && (count.GetValueKind() != System.Text.Json.JsonValueKind.Number || !count.AsValue().TryGetValue(out long whole) || whole < 0))
            {
                problems.Add(where + ": " + key + " must be a whole number of 0 or more");
            }
        }

        if (Number(schema["minimum"]) is { } low && Number(schema["maximum"]) is { } high && low > high)
        {
            problems.Add(where + ": minimum is above maximum");
        }

        if (Number(schema["minLength"]) is { } shortest && Number(schema["maxLength"]) is { } longest && shortest > longest)
        {
            problems.Add(where + ": minLength is above maxLength");
        }

        if (schema["enum"] is { } choices && (choices is not JsonArray values || values.Count == 0))
        {
            problems.Add(where + ": enum must be a list with at least one value");
        }

        JsonObject? properties = schema["properties"] as JsonObject;
        if (schema["properties"] is not null && properties is null)
        {
            problems.Add(where + ": properties must be an object");
        }

        if (schema["required"] is { } required)
        {
            if (required is not JsonArray names || names.Any(static name => Text(name) is null) || names.Select(Text).Distinct().Count() != names.Count)
            {
                problems.Add(where + ": required must be a list of different texts");
            }
            else if (properties is not null && names.Select(Text).FirstOrDefault(name => properties[name!] is null) is { } missing)
            {
                problems.Add(where + ": required names " + missing + ", which is not a property");
            }
        }

        foreach ((string name, JsonNode? inner) in properties ?? [])
        {
            Schema(inner, where + "." + name, schemas, problems);
        }

        foreach (string key in new[] { "anyOf", "oneOf", "allOf" })
        {
            if (schema[key] is { } each)
            {
                if (each is not JsonArray list || list.Count == 0)
                {
                    problems.Add(where + ": " + key + " must be a list with at least one schema");
                    continue;
                }

                for (int at = 0; at < list.Count; at++)
                {
                    Schema(list[at], where + "." + key + "[" + at + "]", schemas, problems);
                }
            }
        }

        if (schema["discriminator"] is { } discriminator && Text(discriminator["propertyName"]) is null)
        {
            problems.Add(where + ": a discriminator needs a propertyName");
        }

        Schema(schema["items"], where + "[]", schemas, problems);
        Schema(schema["additionalProperties"], where + "{}", schemas, problems);
    }

    private static void Keys(JsonObject node, string[] allowed, string where, List<string> problems)
    {
        foreach ((string key, _) in node)
        {
            if (!allowed.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
            {
                problems.Add(where + ": " + key + " is not a field OpenAPI 3.1 knows here");
            }
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static decimal? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number && decimal.TryParse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out decimal number)
            ? number
            : null;
}
