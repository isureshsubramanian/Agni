using System.Text;
using System.Text.Json.Nodes;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed class EdgeSource(IReadOnlyList<CheckedFile> files, CheckedFile entry)
{
    public string Of(AgniType type, JsonNode? value)
    {
        switch (type.Kind)
        {
            case TypeKind.Option:
                return value is null ? "None" : type.Element!.Kind == TypeKind.Option ? $"Some({Of(type.Element, value)})" : Of(type.Element, value);
            case TypeKind.Range:
                return Of(type.Range!.Base.Plain, value);
            case TypeKind.Secret:
                return $"test_secret({DataText.Quote(value!.GetValue<string>())})";
            case TypeKind.Text or TypeKind.CheckedText:
                return DataText.Quote(value!.GetValue<string>());
            case TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Byte:
                string text = Word(value);
                return type.Kind == TypeKind.FloatType && text.All(static letter => char.IsAsciiDigit(letter) || letter == '-') ? text + ".0" : text;
            case TypeKind.List when value is JsonArray items:
                return "[" + string.Join(", ", items.Select(item => Of(type.Element!, item))) + "]";
            case TypeKind.Record when type.Data is { Cases: [var only] } && value is JsonObject made:
                return Named(only.Owner, type.Name) + Fields(only, made);
            case TypeKind.Choice when type.Data is { } data:
                string kind = value is JsonObject whole ? whole[JsonTypes.KindField]!.GetValue<string>() : value!.GetValue<string>();
                CaseSymbol found = data.Cases.First(c => c.JsonName == kind);
                return Named(data, data.Name) + "." + found.Name + (value is JsonObject fields && found.Fields.Count > 0 ? Fields(found, fields) : string.Empty);
            default:
                throw new EdgeUnknownException("Agni cannot write a value of the type " + type.Name);
        }
    }

    public static string Word(JsonNode? value) => value is JsonValue one && one.TryGetValue(out string? text) ? text : value?.ToJsonString() ?? string.Empty;

    public string Named(FunctionSymbol function) => Qualified(files.FirstOrDefault(file => file.Functions.Contains(function)), function.Name);

    private string Named(DataTypeSymbol data, string name) => Qualified(files.FirstOrDefault(file => EdgeFacts.Declares(file, data)), name);

    private string Qualified(CheckedFile? owner, string name) =>
        owner is null || ReferenceEquals(owner, entry) || owner.ModuleName is not { Length: > 0 } module || name.Contains('.', StringComparison.Ordinal) ? name : module + "." + name;

    private string Fields(CaseSymbol shape, JsonObject made)
    {
        var text = new StringBuilder("(");
        foreach (FieldSymbol field in shape.Fields)
        {
            text.Append(text.Length == 1 ? string.Empty : ", ").Append(field.Name).Append(": ").Append(Of(field.Type, made[field.JsonName]));
        }

        return text.Append(')').ToString();
    }
}
