using System.Globalization;
using System.Text.Json.Nodes;

namespace Agni.Cli;

internal sealed record OpenApiChange(bool Breaking, string Route, string Text)
{
    public string Line => (Breaking ? "breaking: " : "harmless: ") + Route + ": " + Text;
}

internal sealed class OpenApiCompare
{
    private static readonly string[] Methods = ["get", "put", "post", "delete"];

    private const int DeepestPlace = 200;

    private static readonly (string Key, string? Open, bool Lower)[] Limits =
    [
        ("minimum", "exclusiveMinimum", true), ("minLength", null, true), ("minItems", null, true),
        ("maximum", "exclusiveMaximum", false), ("maxLength", null, false), ("maxItems", null, false),
    ];

    private readonly JsonNode _old;
    private readonly JsonNode _new;
    private readonly List<OpenApiChange> _changes = [];
    private string _route = string.Empty;

    private OpenApiCompare(JsonNode old, JsonNode now)
    {
        _old = old;
        _new = now;
    }

    public static IReadOnlyList<OpenApiChange> Changes(JsonNode old, JsonNode now)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(now);
        var compare = new OpenApiCompare(old, now);
        compare.Run();
        return [.. compare._changes.Distinct().OrderBy(static change => change.Route, StringComparer.Ordinal).ThenBy(static change => !change.Breaking).ThenBy(static change => change.Text, StringComparer.Ordinal)];
    }

    public static string? Problem(JsonNode? old) =>
        old is JsonObject document && document["openapi"] is JsonValue version && version.TryGetValue(out string? text) && text.StartsWith("3.", StringComparison.Ordinal)
            && document["paths"] is JsonObject
            ? null
            : "the file to compare with is not an OpenAPI 3 file with paths";

    private static JsonNode? At(JsonNode? node, params ReadOnlySpan<string> keys)
    {
        foreach (string key in keys)
        {
            node = node is JsonObject held && held.TryGetPropertyValue(key, out JsonNode? inner) ? inner : null;
        }

        return node;
    }

    private static Dictionary<string, (string Template, JsonObject Operation)> Operations(JsonNode document)
    {
        var found = new Dictionary<string, (string, JsonObject)>(StringComparer.Ordinal);
        if (At(document, "paths") is not JsonObject paths)
        {
            return found;
        }

        foreach ((string template, JsonNode? item) in paths)
        {
            foreach (string method in Methods)
            {
                if (At(item, method) is JsonObject operation)
                {
                    found[method.ToUpperInvariant() + " " + Shape(template)] = (template, operation);
                }
            }
        }

        return found;
    }

    private static string Shape(string template)
    {
        string[] pieces = template.Split('/');
        return string.Join('/', pieces.Select(static piece => piece.StartsWith('{') && piece.EndsWith('}') ? "{}" : piece));
    }

    private void Note(bool breaking, string text) => _changes.Add(new OpenApiChange(breaking, _route, text));

    private void Run()
    {
        Dictionary<string, (string Template, JsonObject Operation)> before = Operations(_old);
        Dictionary<string, (string Template, JsonObject Operation)> after = Operations(_new);
        foreach ((string key, (string template, JsonObject old)) in before)
        {
            _route = key;
            if (!after.TryGetValue(key, out (string Template, JsonObject Operation) found))
            {
                Note(true, "the route is removed");
                continue;
            }

            JsonObject now = found.Operation;
            Inputs(Parameters(old, template), Parameters(now, found.Template));
            Body(old, now);
            Answers(old, now);
            Access(old, now);
            LimitsOf(old, now);
            Rules(old, now);
        }

        foreach (string key in after.Keys.Where(key => !before.ContainsKey(key)))
        {
            _route = key;
            Note(false, "a new route");
        }

        Statics();
    }

    private static Dictionary<string, string[]> StaticAccess(JsonNode document)
    {
        var found = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (JsonObject line in (At(document, OpenApiDocument.Static) as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Text(line["address"]) is { Length: > 0 } address)
            {
                found[address] = Strings(line["access"]);
            }
        }

        return found;
    }

    private void Statics()
    {
        Dictionary<string, string[]> before = StaticAccess(_old);
        Dictionary<string, string[]> after = StaticAccess(_new);
        foreach (string address in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            _route = StaticFacts.Method + " " + address;
            if (!after.TryGetValue(address, out string[]? now))
            {
                Note(true, "the static address is removed");
            }
            else if (!before.TryGetValue(address, out string[]? old))
            {
                Note(false, "a new static address");
            }
            else
            {
                Callers(old, now);
            }
        }
    }

    private static Dictionary<string, JsonObject> Parameters(JsonObject operation, string template)
    {
        var found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        string[] values = [.. template.Split('/').Where(static piece => piece.StartsWith('{') && piece.EndsWith('}'))];
        foreach (JsonObject parameter in (operation["parameters"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string where = Text(parameter["in"]);
            string name = Text(parameter["name"]);
            found[where == "path" ? "path value " + (Array.IndexOf(values, "{" + name + "}") + 1).ToString(CultureInfo.InvariantCulture)
                : where + " " + (where == "header" ? name.ToLowerInvariant() : name)] = parameter;
        }

        return found;
    }

    private void Inputs(Dictionary<string, JsonObject> before, Dictionary<string, JsonObject> after)
    {
        foreach ((string name, JsonObject parameter) in after)
        {
            bool required = parameter["required"] is JsonValue value && value.TryGetValue(out bool yes) && yes;
            if (!before.TryGetValue(name, out JsonObject? was))
            {
                Note(required, required ? "a new required input, " + name : "a new optional input, " + name);
                continue;
            }

            bool wasRequired = was["required"] is JsonValue earlier && earlier.TryGetValue(out bool oldYes) && oldYes;
            if (required && !wasRequired)
            {
                Note(true, "the input " + name + " is required now");
            }
            else if (!required && wasRequired)
            {
                Note(false, "the input " + name + " may be left out now");
            }

            Schema(was["schema"], parameter["schema"], name, input: true, []);
        }

        foreach (string name in before.Keys.Where(name => !after.ContainsKey(name)))
        {
            Note(false, "the input " + name + " is not read any more");
        }
    }

    private void Body(JsonObject old, JsonObject now)
    {
        string[] oldTypes = Media(At(old, "requestBody"));
        string[] newTypes = Media(At(now, "requestBody"));
        JsonNode? before = Content(At(old, "requestBody")).Schema;
        JsonNode? after = Content(At(now, "requestBody")).Schema;
        if (after is not null && before is null)
        {
            Note(true, "a body is required now");
        }
        else if (after is null && before is not null)
        {
            Note(false, "the body is not read any more");
        }
        else if (before is not null && after is not null)
        {
            string[] lost = [.. oldTypes.Where(type => !Takes(newTypes, type))];
            string[] gained = [.. newTypes.Where(type => !Takes(oldTypes, type))];
            if (lost.Length == oldTypes.Length)
            {
                Note(true, "the body is " + string.Join(" or ", newTypes) + " now instead of " + string.Join(" or ", oldTypes));
            }
            else
            {
                foreach (string type in lost)
                {
                    Note(true, "the body may not be " + type + " any more");
                }

                foreach (string type in gained)
                {
                    Note(false, "the body may be " + type + " now");
                }
            }

            Schema(before, after, "body", input: true, []);
        }
    }

    private static string[] Media(JsonNode? holder) =>
        At(holder, "content") is JsonObject content ? [.. content.Select(static pair => pair.Key)] : [];

    private static bool Takes(string[] types, string type) =>
        types.Contains(type, StringComparer.Ordinal) || types.Contains(type.Split('/')[0] + "/" + RouteFacts.AnyKind, StringComparer.Ordinal);

    private static (string? Type, JsonNode? Schema) Content(JsonNode? holder)
    {
        foreach ((string name, JsonNode? media) in At(holder, "content") as JsonObject ?? [])
        {
            return (name, At(media, "schema") ?? new JsonObject());
        }

        return (null, null);
    }

    private static bool IsAnswer(string status) => status.StartsWith('2') || status.StartsWith('3');

    private void Answers(JsonObject old, JsonObject now)
    {
        JsonObject before = old["responses"] as JsonObject ?? [];
        JsonObject after = now["responses"] as JsonObject ?? [];
        Dictionary<string, string> kinds = FailureKinds(after);
        foreach ((string kind, string was) in FailureKinds(before))
        {
            if (kinds.TryGetValue(kind, out string? status) && status != was)
            {
                Note(true, "the failure " + kind + " has status " + status + " now instead of " + was);
            }
        }

        foreach ((string status, JsonNode? answer) in before)
        {
            bool success = IsAnswer(status);
            if (after[status] is not { } kept)
            {
                Note(success, success ? "the answer " + status + " is removed" : "the failure " + status + " is not given any more");
                continue;
            }

            if (!success)
            {
                continue;
            }

            (string? oldType, JsonNode? was) = Content(answer);
            (string? newType, JsonNode? holds) = Content(kept);
            if (oldType != newType)
            {
                Note(true, "the answer " + status + " is " + (newType ?? "empty") + " now instead of " + (oldType ?? "empty"));
            }
            else
            {
                Schema(was, holds, "answer", input: false, []);
            }
        }

        foreach ((string status, _) in after.Where(pair => before[pair.Key] is null))
        {
            Note(false, IsAnswer(status) ? "a new answer " + status : "a new failure " + status);
        }
    }

    private static Dictionary<string, string> FailureKinds(JsonObject responses)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string status, JsonNode? answer) in responses)
        {
            foreach (string kind in Strings(At(answer, "x-agni-kinds")))
            {
                found.TryAdd(kind, status);
            }
        }

        return found;
    }

    private void Access(JsonObject old, JsonObject now)
    {
        Callers(Strings(old["x-agni-access"]), Strings(now["x-agni-access"]));
        if (Strings(now["x-agni-needs"]).Except(Strings(old["x-agni-needs"])).ToArray() is { Length: > 0 } needs)
        {
            Note(true, "stricter access: needs " + string.Join(", ", needs) + " now");
        }
    }

    private void Callers(string[] before, string[] after)
    {
        const string Everybody = "public";
        const string SignedIn = "signed_in";
        const string Key = "key ";
        if (after.Contains(Everybody))
        {
            if (before.Length > 0 && !before.Contains(Everybody))
            {
                Note(false, "looser access: public now");
            }
        }
        else if (before.Contains(Everybody))
        {
            Note(true, "stricter access: not public any more, now " + string.Join(" or ", after));
        }
        else
        {
            string[] lost = [.. before.Except(after).Where(term => !after.Contains(SignedIn) || term.StartsWith(Key, StringComparison.Ordinal))];
            string[] gained = [.. after.Except(before).Where(term => !before.Contains(SignedIn) || term.StartsWith(Key, StringComparison.Ordinal))];
            if (lost.Length > 0)
            {
                Note(true, "stricter access: " + string.Join(" or ", lost) + " may not call any more");
            }

            if (gained.Length > 0)
            {
                Note(false, "looser access: " + string.Join(" or ", gained) + " may call now");
            }
        }
    }

    private void Rules(JsonObject old, JsonObject now)
    {
        static string[] Kept(JsonObject operation) => [.. Strings(operation["x-agni-rules"])
            .Where(static rule => rule.StartsWith(OpenApiDocument.Requires, StringComparison.Ordinal) || rule.StartsWith(OpenApiDocument.OwnedRows, StringComparison.Ordinal))];
        string[] before = Kept(old);
        string[] after = Kept(now);
        foreach (string rule in after.Except(before))
        {
            Note(true, "a new rule: " + rule);
        }

        foreach (string rule in before.Except(after))
        {
            Note(false, "a rule is gone: " + rule);
        }
    }

    private void LimitsOf(JsonObject old, JsonObject now)
    {
        foreach (string limit in new[] { "body", "per_minute", "seconds" })
        {
            decimal? before = OpenApiSchemas.Number(At(old, "x-agni-limits", limit));
            decimal? after = OpenApiSchemas.Number(At(now, "x-agni-limits", limit));
            if (before is { } was && after is { } kept && kept != was)
            {
                Note(kept < was, "the limit " + limit + " is " + (kept < was ? "lower" : "higher") + " now");
            }
        }
    }

    private static JsonNode? Resolve(JsonNode? schema, JsonNode document)
    {
        for (int depth = 0; depth < 32; depth++)
        {
            if (Text(At(schema, "$ref")) is not { Length: > 0 } path)
            {
                return schema;
            }

            schema = path.StartsWith(OpenApiSchemas.RefPrefix, StringComparison.Ordinal)
                ? At(document, "components", "schemas", path[OpenApiSchemas.RefPrefix.Length..])
                : null;
        }

        return null;
    }

    private static (JsonNode? Inner, bool Nullable) Unwrap(JsonNode? schema)
    {
        if (At(schema, "anyOf") is JsonArray choices && choices.Count == 2 && choices.Count(static c => Text(At(c, "type")) == "null") == 1)
        {
            return (choices.First(static c => Text(At(c, "type")) != "null"), true);
        }

        return (schema, false);
    }

    private void Schema(JsonNode? oldWritten, JsonNode? newWritten, string place, bool input, HashSet<string> seen, int depth = 0)
    {
        if (oldWritten is null && newWritten is null)
        {
            return;
        }

        if (depth > DeepestPlace)
        {
            Note(true, "the older file is nested too deeply, so not everything can be compared");
            return;
        }

        (JsonNode? oldInner, bool oldNull) = Unwrap(oldWritten);
        (JsonNode? newInner, bool newNull) = Unwrap(newWritten);
        if (oldNull != newNull)
        {
            bool breaking = input ? oldNull : newNull;
            Note(breaking, place + (newNull ? " may be null now" : " may not be null any more"));
        }

        string oldRef = Text(At(oldInner, "$ref"));
        string newRef = Text(At(newInner, "$ref"));
        if (oldRef.Length > 0 && newRef.Length > 0 && !seen.Add(oldRef + "|" + newRef))
        {
            return;
        }

        if (Resolve(oldInner, _old) is not JsonObject old || Resolve(newInner, _new) is not JsonObject now)
        {
            Note(true, place + " cannot be compared, because one of the files does not describe it");
            return;
        }

        if (ShapeName(old) != ShapeName(now))
        {
            Note(true, place + " changed from " + Described(old) + " to " + Described(now));
            return;
        }

        string oldFormat = Text(old["format"]);
        string newFormat = Text(now["format"]);
        if (oldFormat != newFormat && (input ? newFormat : oldFormat).Length > 0)
        {
            Note(true, place + " changed from " + Described(old) + " to " + Described(now));
        }

        foreach ((string key, string? open, bool lower) in Limits)
        {
            Range(old, now, key, open, lower, place, input);
        }

        Values(Strings(old["enum"]), Strings(now["enum"]), place, input);
        Checks(old, now, place, input);
        Fields(old, now, place, input, seen, depth);
        Schema(old["items"], now["items"], place + "[]", input, seen, depth + 1);
        Schema(old["additionalProperties"] as JsonObject, now["additionalProperties"] as JsonObject, place + "{}", input, seen, depth + 1);
        if (old["oneOf"] is JsonArray oldCases && now["oneOf"] is JsonArray newCases)
        {
            Cases(oldCases, newCases, place, input, seen, depth);
        }
    }

    private static (decimal Value, bool Open)? Bound(JsonObject schema, string key, string? open, bool lower)
    {
        decimal? closed = OpenApiSchemas.Number(schema[key]);
        decimal? outside = open is null ? null : OpenApiSchemas.Number(schema[open]);
        bool whole = Text(schema["type"]) == "integer";
        if (outside is { } edge && whole && Math.Abs(edge) < long.MaxValue)
        {
            outside = null;
            decimal inside = lower ? decimal.Floor(edge) + 1 : decimal.Ceiling(edge) - 1;
            closed = closed is { } other ? lower ? Math.Max(other, inside) : Math.Min(other, inside) : inside;
        }

        return outside is { } far && (closed is not { } near || (lower ? far >= near : far <= near)) ? (far, true)
            : closed is { } value ? (value, false)
            : null;
    }

    private void Range(JsonObject old, JsonObject now, string key, string? open, bool lower, string place, bool input)
    {
        (decimal Value, bool Open)? before = Bound(old, key, open, lower);
        (decimal Value, bool Open)? after = Bound(now, key, open, lower);
        if (before == after)
        {
            return;
        }

        bool narrower = after is { } a && (before is not { } b || (a.Value == b.Value ? a.Open : lower ? a.Value > b.Value : a.Value < b.Value));
        string edge = after is { } kept ? (kept.Open ? open! : key) + " " + kept.Value.ToString(CultureInfo.InvariantCulture) : key + " removed";
        Note(input == narrower, place + (narrower ? " has a narrower range: " : " has a wider range: ") + edge);
    }

    private void Values(string[] before, string[] after, string place, bool input)
    {
        if (before.Length == 0 || after.Length == 0)
        {
            if (before.Length != after.Length)
            {
                Note(input == after.Length > 0, place + (after.Length > 0 ? " only holds " + string.Join(", ", after) + " now" : " may hold any text now"));
            }

            return;
        }

        if (before.Except(after).ToArray() is { Length: > 0 } dropped)
        {
            Note(input, place + " no longer has " + string.Join(", ", dropped));
        }

        if (after.Except(before).ToArray() is { Length: > 0 } added)
        {
            Note(!input, place + " may hold " + string.Join(", ", added) + " now");
        }
    }

    private void Checks(JsonObject old, JsonObject now, string place, bool input)
    {
        static string[] Written(JsonObject schema) =>
        [
            .. Strings(schema[OpenApiSchemas.CheckedRules]),
            .. Text(schema["pattern"]) is { Length: > 0 } pattern ? [ "pattern " + pattern ] : Array.Empty<string>(),
            .. schema["uniqueItems"] is JsonValue unique && unique.TryGetValue(out bool once) && once ? [ "each item once" ] : Array.Empty<string>(),
        ];
        string[] before = Written(old);
        string[] after = Written(now);
        foreach (string rule in after.Except(before))
        {
            Note(input, place + " has a new rule: " + rule);
        }

        foreach (string rule in before.Except(after))
        {
            Note(!input, place + " lost a rule: " + rule);
        }
    }

    private void Fields(JsonNode old, JsonNode now, string place, bool input, HashSet<string> seen, int depth)
    {
        if (At(old, "properties") is not JsonObject before || At(now, "properties") is not JsonObject after)
        {
            return;
        }

        string[] oldRequired = Strings(old["required"]);
        string[] newRequired = Strings(now["required"]);
        foreach ((string name, JsonNode? field) in before)
        {
            string at = place + "." + name;
            if (after[name] is not { } kept)
            {
                Note(true, input ? at + " is not taken any more, so a body that has it is refused" : "the answer field " + at + " is removed");
                continue;
            }

            if (oldRequired.Contains(name) && !newRequired.Contains(name))
            {
                Note(!input, input ? at + " may be left out now" : "the answer field " + at + " may be missing now");
            }
            else if (!oldRequired.Contains(name) && newRequired.Contains(name))
            {
                Note(input, at + " is required now");
            }

            Schema(field, kept, at, input, seen, depth + 1);
        }

        foreach ((string name, _) in after.Where(pair => before[pair.Key] is null))
        {
            bool required = newRequired.Contains(name);
            Note(input && required, input
                ? (required ? "a new required field " : "a new optional field ") + place + "." + name
                : "a new answer field " + place + "." + name);
        }
    }

    private void Cases(JsonArray oldCases, JsonArray newCases, string place, bool input, HashSet<string> seen, int depth)
    {
        static Dictionary<string, JsonNode> Kinds(JsonArray cases) =>
            cases.OfType<JsonObject>().Where(static c => At(c, "properties", "kind", "const") is not null)
                .DistinctBy(static c => Text(At(c, "properties", "kind", "const")), StringComparer.Ordinal)
                .ToDictionary(static c => Text(At(c, "properties", "kind", "const")), static c => (JsonNode)c, StringComparer.Ordinal);
        Dictionary<string, JsonNode> before = Kinds(oldCases);
        Dictionary<string, JsonNode> after = Kinds(newCases);
        foreach ((string kind, JsonNode shape) in before)
        {
            if (!after.TryGetValue(kind, out JsonNode? kept))
            {
                Note(input, place + " no longer has the case " + kind);
                continue;
            }

            Fields(shape, kept, place + "(" + kind + ")", input, seen, depth + 1);
        }

        foreach (string kind in after.Keys.Where(kind => !before.ContainsKey(kind)))
        {
            Note(!input, place + " may hold the case " + kind + " now");
        }
    }

    private static string ShapeName(JsonNode schema) =>
        Text(At(schema, "type")) is { Length: > 0 } type
            ? type == "object" && At(schema, "properties") is not JsonObject ? "map" : type
            : At(schema, "oneOf") is JsonArray ? "choice" : "another shape";

    private static string Described(JsonNode schema) =>
        ShapeName(schema) + (Text(schema["format"]) is { Length: > 0 } format ? " (" + format + ")" : string.Empty);

    private static string Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : node is JsonArray ? node.ToJsonString() : string.Empty;

    private static string[] Strings(JsonNode? node) =>
        node is JsonArray items ? [.. items.Select(static item => item is JsonValue value && value.TryGetValue(out string? text) ? text : item?.ToJsonString() ?? "null")] : [];
}
