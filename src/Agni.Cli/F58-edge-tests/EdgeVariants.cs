using System.Globalization;
using System.Text.Json.Nodes;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed record EdgeVariant(string Name, JsonNode? Value, bool? Fits, string Place)
{
    public bool IsUnclearAddress { get; init; }
}

internal sealed class EdgeVariants(EdgeValues values)
{
    public const string ExtraField = "agni_edge_extra";

    private const string UnknownWord = "AgniEdgeUnknown";

    private const string NotANumber = "not a number";

    private const string Special = "it's <b> \"100%\" & é 茶";

    private const long LargestJson = 9_007_199_254_740_991;

    private const int LongText = 10_000;

    private const int LongWord = 1_000;

    private const int MostItems = 1_000;

    private const int MostDepth = 3;

    public IEnumerable<EdgeVariant> Of(AgniType type, string place, string whole, bool words, int depth = 0)
    {
        string here = place.Length == 0 ? whole : place;
        string shown = here.Length == 0 ? "the value" : here;
        EdgeVariant One(string what, JsonNode? value, bool? fits) => new(shown + " " + what, value, fits, here);
        switch (type.Kind)
        {
            case TypeKind.IntType:
                yield return One("is not a number", NotANumber, false);
                yield return One("is not a whole number", words ? "1.5" : JsonValue.Create(1.5), false);
                yield return One("is one beyond the largest number", EdgeValues.Number(LargestJson + 1, words), false);
                yield return One("is the largest number", EdgeValues.Number(LargestJson, words), true);
                yield return One("is the smallest number", EdgeValues.Number(-LargestJson, words), true);
                yield return One("is 0", EdgeValues.Number(0, words), true);
                yield return One("is -1", EdgeValues.Number(-1, words), true);
                break;
            case TypeKind.Byte:
                yield return One("is not a number", NotANumber, false);
                yield return One("is 256", EdgeValues.Number(256, words), false);
                yield return One("is -1", EdgeValues.Number(-1, words), false);
                yield return One("is 255", EdgeValues.Number(255, words), true);
                yield return One("is 0", EdgeValues.Number(0, words), true);
                break;
            case TypeKind.FloatType:
                yield return One("is not a number", NotANumber, false);
                yield return One("is 0", EdgeValues.Number(0, words), true);
                yield return One("is very large", words ? "1e308" : JsonValue.Create(1e308), true);
                break;
            case TypeKind.Bool:
                yield return One("is neither true nor false", EdgeValues.PlainText, false);
                break;
            case TypeKind.Text:
                if (!words)
                {
                    yield return One("is a number", EdgeValues.Number(7, words: false), false);
                }

                foreach (EdgeVariant text in Texts(One, words))
                {
                    yield return text;
                }

                break;
            case TypeKind.CheckedText:
                foreach (string broken in Broken(type.Name))
                {
                    yield return One("is " + DataText.Quote(broken), broken, false);
                }

                break;
            case TypeKind.Range:
                foreach (EdgeVariant made in Ranged(type.Range!, One, words, depth))
                {
                    yield return made;
                }

                break;
            case TypeKind.Option:
                if (!words)
                {
                    yield return One("is null", null, true);
                }

                foreach (EdgeVariant inner in Of(type.Element!, place, whole, words, depth))
                {
                    yield return inner;
                }

                break;
            case TypeKind.List:
                yield return One("is not a list", EdgeValues.PlainText, false);
                yield return One(string.Create(CultureInfo.InvariantCulture, $"has {MostItems + 1} items"), Repeated(type), false) with { Place = string.Empty };
                yield return One("is empty", new JsonArray(), true);
                foreach (EdgeVariant item in Item(type, here == whole ? string.Empty : place + "[0]", depth))
                {
                    yield return item;
                }

                break;
            case TypeKind.Map or TypeKind.Set:
                yield return One(type.Kind == TypeKind.Map ? "is not an object" : "is not a list", EdgeValues.PlainText, false);
                break;
            case TypeKind.Record when type.Data is { Cases: [var only] }:
                if (!words || place.Length > 0)
                {
                    yield return One("is not an object", EdgeValues.PlainText, false);
                }

                foreach (EdgeVariant field in Fields(only, (JsonObject)values.Valid(type, depth: depth)!, place, words, depth))
                {
                    yield return field;
                }

                break;
            case TypeKind.Choice when type.Data is { } data:
                foreach (EdgeVariant choice in Choices(data, One, place, words, depth))
                {
                    yield return choice;
                }

                break;
            default:
                break;
        }
    }

    private static IEnumerable<EdgeVariant> Texts(Func<string, JsonNode?, bool?, EdgeVariant> one, bool words)
    {
        int length = words ? LongWord : LongText;
        yield return one(string.Create(CultureInfo.InvariantCulture, $"has {length} characters"), EdgeValues.LongText(length), true);
        yield return one("is empty", string.Empty, true);
        yield return one("holds quotes, signs and letters of other languages", Special, true);
    }

    private static IEnumerable<string> Broken(string kind)
    {
        string[] tried = kind switch
        {
            WebValueChecks.Email => ["edge", "edge@", "@example.com"],
            WebValueChecks.Date => ["2026-02-30", "25.12.2026", "tomorrow"],
            WebValueChecks.Moment => ["2026-12-25", "2026-12-25T25:00:00Z"],
            WebValueChecks.FilePath => ["../edge.txt", "/etc/edge", "C:\\edge"],
            WebValueChecks.HeaderValue => ["a\nb"],
            WebValueChecks.SitePath => ["https://example.com/", "//example.com/edge", "edge"],
            WebValueChecks.WebAddress => ["http://example.com/", "https://127.0.0.1/", "edge"],
            _ => [],
        };
        return tried.Where(text => !WebValueChecks.Fits(text, kind));
    }

    private IEnumerable<EdgeVariant> Ranged(RangeTypeSymbol range, Func<string, JsonNode?, bool?, EdgeVariant> one, bool words, int depth)
    {
        AgniType plain = range.Base.Plain;
        switch (plain.Kind)
        {
            case TypeKind.IntType or TypeKind.Byte:
                yield return one("is not a number", NotANumber, false);
                foreach (long number in EdgeValues.Around(range).Concat(plain.Kind == TypeKind.Byte ? [byte.MaxValue, byte.MaxValue + 1, 0, -1] : [LargestJson, -LargestJson]).Distinct())
                {
                    if (words || number is >= -LargestJson and <= LargestJson)
                    {
                        yield return one("is " + number.ToString(CultureInfo.InvariantCulture), EdgeValues.Number(number, words), values.Holds(range, number));
                    }
                }

                break;
            case TypeKind.FloatType:
                yield return one("is not a number", NotANumber, false);
                foreach (long number in EdgeValues.Around(range))
                {
                    yield return one("is " + number.ToString(CultureInfo.InvariantCulture), EdgeValues.Number(number, words), values.Holds(range, (double)number));
                }

                break;
            case TypeKind.Text:
                foreach (long length in EdgeValues.Lengths([.. EdgeValues.Around(range), 0]).Where(length => !words || length <= LongWord))
                {
                    string text = EdgeValues.LongText(length);
                    yield return one(string.Create(CultureInfo.InvariantCulture, $"has {length} characters"), text, values.Holds(range, text));
                }

                break;
            case TypeKind.List:
                yield return one("is not a list", EdgeValues.PlainText, false);
                foreach (long length in EdgeValues.Lengths([.. EdgeValues.Around(range), 0]).Where(static length => length <= MostItems))
                {
                    yield return one(string.Create(CultureInfo.InvariantCulture, $"has {length} items"), values.Items(plain, (int)length, depth), values.Holds(range, EdgeValues.LongText(length)));
                }

                break;
            default:
                break;
        }
    }

    private IEnumerable<EdgeVariant> Item(AgniType list, string place, int depth)
    {
        if (depth >= MostDepth)
        {
            yield break;
        }

        foreach (EdgeVariant item in Of(list.Element!, place, string.Empty, words: false, depth + 1))
        {
            yield return item with { Value = new JsonArray(item.Value?.DeepClone()) };
        }
    }

    private JsonArray Repeated(AgniType list) => values.Items(list, MostItems + 1, 2);

    private IEnumerable<EdgeVariant> Fields(CaseSymbol shape, JsonObject valid, string place, bool words, int depth)
    {
        JsonObject With(string name, JsonNode? value)
        {
            var changed = (JsonObject)valid.DeepClone();
            changed[name] = value?.DeepClone();
            return changed;
        }

        foreach (FieldSymbol field in shape.Fields)
        {
            string at = Join(place, field.JsonName);
            var without = (JsonObject)valid.DeepClone();
            without.Remove(field.JsonName);
            yield return new EdgeVariant((at.Length == 0 ? "a field" : at) + " is missing", without, field.Type.Kind == TypeKind.Option, at);
        }

        yield return new EdgeVariant("a field that is not known", With(ExtraField, EdgeValues.PlainText), false, Join(place, ExtraField));
        if (depth >= MostDepth)
        {
            yield break;
        }

        foreach (FieldSymbol field in shape.Fields)
        {
            string at = Join(place, field.JsonName);
            foreach (EdgeVariant inner in Of(field.Type, at, string.Empty, words || field.IsJsonText, depth + 1))
            {
                yield return inner with { Value = With(field.JsonName, inner.Value) };
            }
        }
    }

    private IEnumerable<EdgeVariant> Choices(DataTypeSymbol data, Func<string, JsonNode?, bool?, EdgeVariant> one, string place, bool words, int depth)
    {
        if (data.Cases.All(static c => c.Fields.Count == 0))
        {
            yield return one("is an unknown case", UnknownWord, false);
            foreach (CaseSymbol made in data.Cases)
            {
                yield return one("is " + made.JsonName, JsonValue.Create(made.JsonName), true);
            }

            yield break;
        }

        yield return one("is an unknown case", new JsonObject { [JsonTypes.KindField] = UnknownWord }, false) with { Place = Join(place, JsonTypes.KindField) };
        foreach (CaseSymbol made in data.Cases)
        {
            var valid = (JsonObject)values.Choice(data, made, depth);
            yield return one("is " + made.JsonName, valid, true);
            foreach (EdgeVariant field in Fields(made, valid, place, words, depth))
            {
                yield return field with { Name = made.JsonName + ": " + field.Name };
            }
        }
    }

    private static string Join(string place, string name) =>
        !name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-') ? string.Empty
            : place.Length == 0 ? name : place + "." + name;
}
