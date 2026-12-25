using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed class OpenApiSchemas
{
    public const string ProblemName = "Problem";

    public const string RefPrefix = "#/components/schemas/";

    private const long LargestWhole = 9_007_199_254_740_991;

    public const string CheckedRules = "x-agni-where";

    private readonly SortedDictionary<string, JsonObject> _named = new(StringComparer.Ordinal);

    private readonly Dictionary<string, AgniType> _owners = new(StringComparer.Ordinal);

    public JsonObject Components()
    {
        var schemas = new JsonObject();
        foreach ((string name, JsonObject schema) in _named)
        {
            schemas[name] = schema.DeepClone();
        }

        return schemas;
    }

    public static JsonObject Ref(string name) => new() { ["$ref"] = RefPrefix + name };

    public JsonObject Problem()
    {
        if (!_named.ContainsKey(ProblemName))
        {
            _named[ProblemName] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["type"] = new JsonObject { ["type"] = "string" },
                    ["title"] = new JsonObject { ["type"] = "string" },
                    ["status"] = new JsonObject { ["type"] = "integer" },
                    ["number"] = new JsonObject { ["type"] = "string" },
                    ["problems"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["place"] = new JsonObject { ["type"] = "string" },
                                ["message"] = new JsonObject { ["type"] = "string" },
                            },
                            ["required"] = new JsonArray("place", "message"),
                        },
                    },
                },
                ["required"] = new JsonArray("type", "title", "status", "number"),
            };
        }

        return Ref(ProblemName);
    }

    public JsonObject Of(AgniType type, string place, List<string> rules, bool asText = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(rules);
        switch (type.Kind)
        {
            case TypeKind.IntType:
                return asText
                    ? new JsonObject { ["type"] = "string", ["pattern"] = "^-?[0-9]+$" }
                    : new JsonObject { ["type"] = "integer", ["format"] = "int64", ["minimum"] = -LargestWhole, ["maximum"] = LargestWhole };
            case TypeKind.FloatType:
                return new JsonObject { ["type"] = "number" };
            case TypeKind.Byte:
                return new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 255 };
            case TypeKind.Bool:
                return new JsonObject { ["type"] = "boolean" };
            case TypeKind.Text:
                return new JsonObject { ["type"] = "string" };
            case TypeKind.Secret:
                return new JsonObject { ["type"] = "string", ["format"] = "password", ["writeOnly"] = true };
            case TypeKind.CheckedText:
                return Checked(type, place, rules);
            case TypeKind.Range:
                return Ranged(type, place, rules, asText);
            case TypeKind.Option:
                return new JsonObject { ["anyOf"] = new JsonArray(Of(type.Element!, place, rules, asText), new JsonObject { ["type"] = "null" }) };
            case TypeKind.List:
                return new JsonObject { ["type"] = "array", ["items"] = Of(type.Element!, place + "[]", rules) };
            case TypeKind.Set:
                return new JsonObject { ["type"] = "array", ["uniqueItems"] = true, ["items"] = Of(type.Element!, place + "[]", rules) };
            case TypeKind.Map:
                return new JsonObject { ["type"] = "object", ["additionalProperties"] = Of(type.Element!, place + "{}", rules) };
            case TypeKind.Record or TypeKind.Choice when type.Data is { } data:
                return Named(type, data, rules);
            default:
                rules.Add(place + ": " + type.Name + " has no JSON form that OpenAPI can describe");
                return new JsonObject();
        }
    }

    public static string KeyOf(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var key = new StringBuilder();
        foreach (char letter in type.Name)
        {
            bool plain = char.IsAsciiLetterOrDigit(letter) || letter is '.' or '-' or '_';
            if (plain)
            {
                key.Append(letter);
            }
            else if (key.Length > 0 && key[^1] != '_')
            {
                key.Append('_');
            }
        }

        return key.ToString().TrimEnd('_');
    }

    public static string KindOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var kind = new StringBuilder();
        foreach (char letter in name)
        {
            if (char.IsAsciiLetterUpper(letter) && kind.Length > 0)
            {
                kind.Append('-');
            }

            kind.Append(char.IsAsciiLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : '-');
        }

        return kind.ToString();
    }

    private JsonObject Named(AgniType type, DataTypeSymbol data, List<string> rules)
    {
        string plain = KeyOf(type);
        string key = plain;
        for (int next = 2; key == ProblemName || _owners.ContainsKey(key); next++)
        {
            if (_owners.TryGetValue(key, out AgniType? owner) && Same(owner, type))
            {
                return Ref(key);
            }

            key = plain + "_" + next.ToString(CultureInfo.InvariantCulture);
        }

        _owners[key] = type;
        var made = new JsonObject();
        _named[key] = made;
        if (type.Kind == TypeKind.Record)
        {
            Fill(made, data.Cases[0], key, rules);
        }
        else if (data.Cases.All(static c => c.Fields.Count == 0))
        {
            made["type"] = "string";
            made["enum"] = new JsonArray([.. data.Cases.Select(static c => (JsonNode)JsonValue.Create(c.JsonName))]);
        }
        else
        {
            var each = new JsonArray();
            foreach (CaseSymbol choice in data.Cases)
            {
                var one = new JsonObject();
                Fill(one, choice, key + "." + choice.Name, rules, kind: choice.JsonName);
                each.Add(one);
            }

            made["oneOf"] = each;
            made["discriminator"] = new JsonObject { ["propertyName"] = JsonTypes.KindField };
        }

        return Ref(key);
    }

    private static bool Same(AgniType one, AgniType other)
    {
        if (ReferenceEquals(one, other))
        {
            return true;
        }

        return one.Kind == other.Kind && one.Data is { } first && other.Data is { } second && first.Definition.Name == second.Definition.Name
            && (ReferenceEquals(first.Definition, second.Definition) || first.Definition.Declaration is null && second.Definition.Declaration is null)
            && first.Arguments.Count == second.Arguments.Count && first.Arguments.Zip(second.Arguments).All(static pair => Same(pair.First, pair.Second));
    }

    private void Fill(JsonObject made, CaseSymbol shape, string place, List<string> rules, string? kind = null)
    {
        made["type"] = "object";
        var properties = new JsonObject();
        var required = new JsonArray();
        if (kind is not null)
        {
            properties[JsonTypes.KindField] = new JsonObject { ["type"] = "string", ["const"] = kind };
            required.Add(JsonTypes.KindField);
        }

        foreach (FieldSymbol field in shape.Fields)
        {
            properties[field.JsonName] = Of(field.Type, place + "." + field.Name, rules, field.IsJsonText);
            if (field.Type.Kind != TypeKind.Option)
            {
                required.Add(field.JsonName);
            }
        }

        made["properties"] = properties;
        made["required"] = required;
        made["additionalProperties"] = false;
    }

    private static JsonObject Checked(AgniType type, string place, List<string> rules)
    {
        var made = new JsonObject { ["type"] = "string" };
        string? format = type.Name switch
        {
            "Email" => "email",
            "Date" => "date",
            "Moment" => "date-time",
            "WebAddress" => "uri",
            _ => null,
        };
        if (format is not null)
        {
            made["format"] = format;
        }

        if (format is null or "uri")
        {
            rules.Add(place + ": checked as " + type.Name);
            made[CheckedRules] = new JsonArray("checked as " + type.Name);
        }

        made["x-agni-type"] = type.Name;
        return made;
    }

    private JsonObject Ranged(AgniType type, string place, List<string> rules, bool asText)
    {
        RangeTypeSymbol range = type.Range!;
        JsonObject made = Of(range.Base.Plain, place, rules, asText);
        bool length = range.Base.Plain.Kind is TypeKind.Text or TypeKind.List or TypeKind.Set or TypeKind.Map;
        bool text = range.Base.Plain.Kind == TypeKind.Text;
        var where = new JsonArray();
        foreach (RangeTypeSymbol rule in range.Chain)
        {
            if (!Bounds(made, rule.RuleText, length, text, asText))
            {
                string written = string.Join(' ', rule.RuleText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                rules.Add(place + ": " + rule.Name + " where " + written);
                where.Add("where " + written);
            }
        }

        if (where.Count > 0)
        {
            made[CheckedRules] = where;
        }

        made["x-agni-type"] = range.Name;
        return made;
    }

    private static bool Bounds(JsonObject made, string ruleText, bool length, bool text, bool asText)
    {
        string written = string.Join(' ', ruleText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var found = new List<(string Key, decimal Number)>();
        foreach (string part in written.Split(" and "))
        {
            if (part.Split(' ') is not [var subject, var sign, var number]
                || !decimal.TryParse(number.Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
            {
                return false;
            }

            bool counted = subject == "value.length";
            if (!counted && subject != "value" || counted && !length || !counted && (length || asText))
            {
                return false;
            }

            string min = counted ? (text ? "minLength" : "minItems") : "minimum";
            string max = counted ? (text ? "maxLength" : "maxItems") : "maximum";
            switch (sign)
            {
                case ">=":
                    found.Add((min, value));
                    break;
                case "<=":
                    found.Add((max, value));
                    break;
                case ">" when counted:
                    found.Add((min, value + 1));
                    break;
                case "<" when counted:
                    found.Add((max, value - 1));
                    break;
                case ">":
                    found.Add(("exclusiveMinimum", value));
                    break;
                case "<":
                    found.Add(("exclusiveMaximum", value));
                    break;
                case "==":
                    found.Add((min, value));
                    found.Add((max, value));
                    break;
                default:
                    return false;
            }
        }

        foreach ((string key, decimal number) in found)
        {
            bool lower = key.StartsWith("min", StringComparison.Ordinal) || key == "exclusiveMinimum";
            decimal kept = Number(made[key]) is { } before
                ? (lower ? Math.Max(before, number) : Math.Min(before, number))
                : number;
            made[key] = kept == decimal.Truncate(kept) && Math.Abs(kept) <= long.MaxValue ? JsonValue.Create((long)kept) : JsonValue.Create(kept);
        }

        return true;
    }

    public static decimal? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number)
            ? number
            : null;
}
