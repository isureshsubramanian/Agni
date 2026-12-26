using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed partial class EdgeValues(IReadOnlyList<CheckedFile> files)
{
    public const string PlainText = "edge";

    public const string OtherDay = "2001-02-03";

    public const string OtherMoment = "2001-02-03T04:05:06Z";

    private const int MostDepth = 6;

    private const int LongestTried = 20_000;

    private static readonly long[] s_usual = [1, 0, 2, 10, 100, 1000, -1];

    public string? TextMark { get; init; }

    public bool? Holds(RangeTypeSymbol range, object value) => range.Base.Plain.Kind == TypeKind.Byte && value is long and (< byte.MinValue or > byte.MaxValue) ? false : EdgeFacts.RuleHolds(files, range, value);

    public JsonNode? Valid(AgniType type, bool words = false, int depth = 0)
    {
        if (depth > MostDepth)
        {
            throw new EdgeUnknownException(type.Name + " holds itself too deeply");
        }

        switch (type.Kind)
        {
            case TypeKind.IntType or TypeKind.Byte:
                return Number(1, words);
            case TypeKind.FloatType:
                return words ? "1.5" : JsonValue.Create(1.5);
            case TypeKind.Bool:
                return words ? "true" : JsonValue.Create(true);
            case TypeKind.Text:
                return TextMark ?? PlainText;
            case TypeKind.Secret:
                return "agni-edge-secret-word";
            case TypeKind.CheckedText:
                return Sample(type.Name);
            case TypeKind.Option:
                return depth > 2 ? null : Valid(type.Element!, words, depth + 1);
            case TypeKind.Range:
                return ValidRange(type.Range!, words, depth);
            case TypeKind.List or TypeKind.Set:
                return Items(type, depth > 2 ? 0 : 1, depth);
            case TypeKind.Map:
                return type.Key!.Kind == TypeKind.Text && depth <= 2
                    ? new JsonObject { [PlainText] = Valid(type.Element!, depth: depth + 1) }
                    : new JsonObject();
            case TypeKind.Record when type.Data is { Cases: [var only] }:
                return Fields(new JsonObject(), only, depth);
            case TypeKind.Choice when type.Data is { Cases.Count: > 0 } data:
                return Choice(data, data.Cases.FirstOrDefault(static c => c.Fields.Count == 0) ?? data.Cases[0], depth);
            default:
                throw new EdgeUnknownException("Agni cannot make a value of the type " + type.Name);
        }
    }

    public JsonNode Choice(DataTypeSymbol data, CaseSymbol made, int depth) =>
        data.Cases.All(static c => c.Fields.Count == 0)
            ? JsonValue.Create(made.JsonName)
            : Fields(new JsonObject { [JsonTypes.KindField] = made.JsonName }, made, depth);

    public JsonNode? ValidField(FieldSymbol field, int depth) => Valid(field.Type, field.IsJsonText, depth);

    public JsonArray Items(AgniType list, int count, int depth)
    {
        var items = new JsonArray();
        for (int at = 0; at < count; at++)
        {
            items.Add(Valid(list.Element!, depth: depth + 1));
        }

        return items;
    }

    public static JsonNode Number(long number, bool words) =>
        words ? JsonValue.Create(number.ToString(CultureInfo.InvariantCulture)) : JsonValue.Create(number);

    public static string Sample(string checkedKind)
    {
        string text = checkedKind switch
        {
            WebValueChecks.Email => "edge@example.com",
            WebValueChecks.Date => "2026-12-25",
            WebValueChecks.Moment => "2026-12-25T10:30:00Z",
            WebValueChecks.FilePath => "edge.txt",
            WebValueChecks.HeaderValue => PlainText,
            WebValueChecks.SitePath => "/edge",
            WebValueChecks.WebAddress => "https://example.com/edge",
            _ => string.Empty,
        };
        return text.Length > 0 && WebValueChecks.Fits(text, checkedKind) ? text : throw new EdgeUnknownException("Agni cannot make a value of the type " + checkedKind);
    }

    public static IReadOnlyList<long> Limits(RangeTypeSymbol range) =>
        [.. range.Chain.SelectMany(static rule => WholeNumbers().Matches(rule.RuleText))
            .Select(static found => long.TryParse(found.Value.Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? number : (long?)null)
            .OfType<long>().Distinct().Order()];

    public static IEnumerable<long> Around(RangeTypeSymbol range) =>
        Limits(range).SelectMany(static limit => new[] { limit == long.MinValue ? limit : limit - 1, limit, limit == long.MaxValue ? limit : limit + 1 }).Distinct();

    public static IReadOnlyList<string> Words(RangeTypeSymbol range) =>
        [.. range.Chain.SelectMany(static rule => Quotes().Matches(rule.RuleText)).Select(static found => found.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    public static string LongText(long length) => new('a', (int)length);

    private JsonNode? ValidRange(RangeTypeSymbol range, bool words, int depth)
    {
        AgniType plain = range.Base.Plain;
        long[] numbers = [.. s_usual, .. Around(range)];
        switch (plain.Kind)
        {
            case TypeKind.IntType or TypeKind.Byte:
                return Number(numbers.Cast<long?>().FirstOrDefault(number => Holds(range, number!.Value) == true) ?? throw None(range), words);
            case TypeKind.FloatType:
                double fits = numbers.Select(static number => (double)number).Concat(numbers.Select(static number => number + 0.5)).Cast<double?>()
                    .FirstOrDefault(number => Holds(range, number!.Value) == true) ?? throw None(range);
                return words ? fits.ToString("R", CultureInfo.InvariantCulture) : JsonValue.Create(fits);
            case TypeKind.Text:
                return new[] { TextMark, PlainText }.OfType<string>().Concat(Words(range)).Concat(Lengths(numbers).Select(LongText)).FirstOrDefault(text => Holds(range, text) == true) ?? throw None(range);
            case TypeKind.List:
                return Items(plain, (int)(Lengths(numbers).Cast<long?>().FirstOrDefault(length => length <= 1000 && Holds(range, LongText(length!.Value)) == true) ?? throw None(range)), depth);
            default:
                throw None(range);
        }
    }

    public JsonNode? OtherThanValid(AgniType type)
    {
        string first = EdgeSource.Word(Valid(type));
        switch (type.Kind)
        {
            case TypeKind.CheckedText:
                return type.Name switch
                {
                    WebValueChecks.Date => OtherDay,
                    WebValueChecks.Moment => OtherMoment,
                    _ => null,
                };
            case TypeKind.Choice when type.Data is { } data && data.Cases.All(static c => c.Fields.Count == 0):
                return data.Cases.Select(static c => c.JsonName).FirstOrDefault(name => name != first) is { } other ? JsonValue.Create(other) : null;
            case TypeKind.Range when type.Range is { Base.Plain.Kind: TypeKind.IntType or TypeKind.Byte } range:
                long[] numbers = [2, 3, .. s_usual, .. Around(range)];
                return numbers.Where(number => number.ToString(CultureInfo.InvariantCulture) != first && Holds(range, number) == true).Select(static number => Number(number, words: false)).FirstOrDefault();
            default:
                return null;
        }
    }

    public static IEnumerable<long> Lengths(IEnumerable<long> numbers) => numbers.Where(static number => number is >= 0 and <= LongestTried).Distinct();

    private static EdgeUnknownException None(RangeTypeSymbol range) => new("Agni found no value that fits " + range.Name + " where " + range.RuleText);

    private JsonObject Fields(JsonObject made, CaseSymbol shape, int depth)
    {
        foreach (FieldSymbol field in shape.Fields)
        {
            made[field.JsonName] = ValidField(field, depth + 1);
        }

        return made;
    }

    [GeneratedRegex(@"(?<![\w.""])-?[0-9][0-9_]*(?![\w.])")]
    private static partial Regex WholeNumbers();

    [GeneratedRegex("\"([^\"\\\\{}]*)\"")]
    private static partial Regex Quotes();
}

internal sealed class EdgeUnknownException(string message) : Exception(message);
