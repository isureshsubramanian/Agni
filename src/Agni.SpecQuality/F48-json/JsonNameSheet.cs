using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.SpecQuality;

public sealed record SheetJsonName(string Text, TextSpan Span);

public sealed record SheetJsonType(string Name, IReadOnlyList<SheetJsonName> Names, TextSpan Span, bool IsInJson)
{
    public string Shown => JsonNameSheet.Shown(Names.Select(static n => n.Text));
}

public static class JsonNameSheet
{
    public const string Field = "jsonNames";

    public static IReadOnlyList<SheetJsonType> Collect(CheckedFile? file, CheckedProgram? program)
    {
        if (file is null)
        {
            return [];
        }

        var used = new Dictionary<DataTypeSymbol, TextSpan>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        foreach ((TextSpan at, AgniType type) in file.JsonCalls.Select(static c => (c.Key.Span, c.Value.Type)).OrderBy(static c => c.Span.Start))
        {
            Walk(type, at);
        }

        IEnumerable<SheetJsonType> own = file.DataTypes.Where(IsPublicData)
            .Select(data => Describe(data, null, data.NameSpan, used.ContainsKey(data) || HasMark(data)));
        IEnumerable<SheetJsonType> imported = used.Where(entry => IsPublicData(entry.Key) && ModuleOf(entry.Key) is not null)
            .Select(entry => Describe(entry.Key, ModuleOf(entry.Key), entry.Value, isInJson: true));
        return [.. own.Concat(imported).DistinctBy(static type => type.Name, StringComparer.Ordinal)];

        void Walk(AgniType type, TextSpan at)
        {
            if (type.IsError || !seen.Add(type))
            {
                return;
            }

            if (type.Data is { IsBuiltIn: false } data)
            {
                used.TryAdd(data.Definition, at);
            }

            foreach (AgniType inner in JsonTypes.Inside(type))
            {
                Walk(inner, at);
            }
        }

        string? ModuleOf(DataTypeSymbol data) =>
            data.Declaration is { } declaration && program?.FileOf(declaration) is { ModuleName: { } module } owner && !ReferenceEquals(owner, file)
                ? PackageContractModule.WithoutMark(module) is var plain && plain == module ? module : "package " + plain
                : null;
    }

    public static string Shown(IEnumerable<string> names) =>
        string.Join(", ", names) is { Length: > 0 } text ? LibraryTextSheet.Shown(text) : "no names";

    internal static void WriteText(StringBuilder text, IReadOnlyList<SheetJsonType> types)
    {
        SheetJsonType[] written = [.. types.Where(static t => t.IsInJson)];
        if (written.Length == 0)
        {
            return;
        }

        text.Append("\nJSON names, which other programs may rely on:\n");
        foreach (SheetJsonType type in written)
        {
            text.Append("   ").Append(type.Name).Append(": ").Append(type.Shown).Append('\n');
        }
    }

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SheetJsonType> types)
    {
        SheetJsonType[] written = [.. types.Where(static t => t.IsInJson)];
        if (written.Length == 0)
        {
            return;
        }

        writer.WriteStartArray(Field);
        foreach (SheetJsonType type in written)
        {
            writer.WriteStartObject();
            writer.WriteString("name", type.Name);
            writer.WriteStartArray("names");
            foreach (SheetJsonName name in type.Names)
            {
                writer.WriteStringValue(name.Text);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool IsPublicData(DataTypeSymbol data) => data is { IsPublic: true, IsBuiltIn: false, IsKeeper: false };

    private static bool HasMark(DataTypeSymbol data) =>
        data.Cases.Any(made => made.HasJsonMark || made.Fields.Any(static f => f.HasJsonMark));

    private static SheetJsonType Describe(DataTypeSymbol data, string? module, TextSpan span, bool isInJson)
    {
        var names = new List<SheetJsonName>();
        TextSpan At(TextSpan own) => module is null ? own : span;
        if (data.IsChoice && !JsonTypes.IsPlainChoice(data))
        {
            names.Add(new SheetJsonName(Quoted(JsonTypes.KindField), span));
        }

        foreach (CaseSymbol made in data.Cases)
        {
            string inside = string.Empty;
            if (data.IsChoice)
            {
                names.Add(new SheetJsonName("case " + Quoted(made.JsonName), At(made.NameSpan)));
                inside = " in " + Quoted(made.JsonName);
            }

            names.AddRange(made.Fields.Select(f => new SheetJsonName(Quoted(f.JsonName) + inside + (f.IsJsonText ? " as text" : string.Empty), At(f.NameSpan))));
        }

        return new SheetJsonType(module is null ? data.Name : module + "." + data.Name, names, span, isInJson);
    }

    private static string Quoted(string name) =>
        "\"" + name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
