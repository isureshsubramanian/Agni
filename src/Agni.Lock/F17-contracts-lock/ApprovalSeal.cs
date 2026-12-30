using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agni.Lock;

public static class ApprovalSeal
{
    public const string Field = "approvalFingerprint";

    public const string Changed =
        "it was changed after Agni wrote it, by hand or by a git merge. Restore one reviewed version, then approve again if something is missing";

    private static readonly JsonSerializerOptions Layout = new() { WriteIndented = true };

    public static bool? Fits(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(Field, out JsonElement seal))
        {
            return null;
        }

        return seal.ValueKind == JsonValueKind.String && string.Equals(seal.GetString(), Of(root), StringComparison.Ordinal);
    }

    public static string Apply(string text, bool add)
    {
        ArgumentNullException.ThrowIfNull(text);
        string? old;
        string now;
        using (JsonDocument document = JsonDocument.Parse(text))
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return text;
            }

            old = root.TryGetProperty(Field, out JsonElement seal) && seal.ValueKind == JsonValueKind.String ? seal.GetString() : null;
            if (old is null && !add)
            {
                return text;
            }

            now = Of(root);
        }

        if (old is { Length: 64 })
        {
            return text.Replace("\"" + old + "\"", "\"" + now + "\"", StringComparison.Ordinal);
        }

        JsonObject node = JsonNode.Parse(text)!.AsObject();
        node.Remove(Field);
        node.Insert(0, Field, JsonValue.Create(now));
        return node.ToJsonString(Layout) + "\n";
    }

    private static string Of(JsonElement root)
    {
        var text = new StringBuilder();
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!property.NameEquals(Field))
            {
                AddText(text, property.Name);
                Add(text, property.Value);
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Add(StringBuilder text, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                text.Append('{');
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    AddText(text, property.Name);
                    Add(text, property.Value);
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                foreach (JsonElement item in value.EnumerateArray())
                {
                    Add(text, item);
                }

                text.Append(']');
                break;
            case JsonValueKind.String:
                AddText(text, value.GetString()!);
                break;
            default:
                text.Append(value.GetRawText()).Append(';');
                break;
        }
    }

    private static void AddText(StringBuilder text, string value) =>
        text.Append(CultureInfo.InvariantCulture, $"\"{value.Length}:").Append(value);
}

public sealed record ApprovalStamp(string? Name, string Date)
{
    public const string Field = "lastApproval";

    public const string NotChecked = "name typed, not checked";

    public string Display => Name is null
        ? $"Approved on {Date} (no name given)"
        : $"Approved by {Name} on {Date} ({NotChecked})";

    public static ApprovalStamp Now(string? name) =>
        new(name, DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public JsonObject ToJson() => new() { ["name"] = Name, ["date"] = Date };

    public void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject(Field);
        writer.WriteString("name", Name);
        writer.WriteString("date", Date);
        writer.WriteBoolean("nameChecked", false);
        writer.WriteEndObject();
    }

    internal static ApprovalStamp? Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(Field, out JsonElement value))
        {
            return null;
        }

        string? name = null;
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("date", out JsonElement date) || date.ValueKind != JsonValueKind.String
            || !DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || (value.TryGetProperty("name", out JsonElement given) && given.ValueKind != JsonValueKind.Null
                && (given.ValueKind != JsonValueKind.String || !NamedApprovals.Valid(name = given.GetString()!))))
        {
            problems.Add("its \"lastApproval\" needs a date and a valid name");
            return null;
        }

        return new ApprovalStamp(name, date.GetString()!);
    }
}
