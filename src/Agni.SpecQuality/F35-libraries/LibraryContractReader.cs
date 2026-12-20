using System.Globalization;
using System.Text.Json;

namespace Agni.SpecQuality;

internal sealed class LibraryContractReader
{
    private static readonly string[] TopFields = ["formatVersion", "library", "functions", "types", "interfaces", "typeRules", "keeperRules", "externalInterfaces"];

    private static readonly string[] FunctionFields = ["name", "header", "intent", "verdict", "promises"];

    private static readonly string[] PromiseFields = ["kind", "text", "verdict", "bound", "broken"];

    private static readonly string[] TypeFields = ["kind", "name", "header", "members", "provides"];

    private static readonly string[] InterfaceFields = ["name", "header", "members"];

    private static readonly string[] RuleFields = ["name", "text", "reading", "uses"];

    private readonly List<string> _problems = [];

    public static LibraryContractRead Read(ReadOnlyMemory<byte> json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
        }
        catch (JsonException error)
        {
            return new LibraryContractRead(null, ["The library contract is not valid JSON: " + error.Message]);
        }
        catch (ArgumentException error)
        {
            return new LibraryContractRead(null, ["The library contract is not valid JSON: " + error.Message]);
        }

        using (document)
        {
            var reader = new LibraryContractReader();
            LibraryContract? contract = reader.Contract(document.RootElement);
            return reader._problems.Count > 0 ? new LibraryContractRead(null, reader._problems) : new LibraryContractRead(contract, []);
        }
    }

    private LibraryContract? Contract(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            _problems.Add("The library contract must be a JSON object; found " + Describe(root) + ".");
            return null;
        }

        if (!root.TryGetProperty("formatVersion", out JsonElement version))
        {
            _problems.Add("The library contract has no formatVersion field.");
            return null;
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number))
        {
            _problems.Add("formatVersion must be a whole number; found " + Describe(version) + ".");
            return null;
        }

        if (number > LibraryContract.CurrentFormatVersion)
        {
            _problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"The library contract uses format version {number}, which is newer than this Agni reads (version {LibraryContract.CurrentFormatVersion}). Update Agni to use this library."));
            return null;
        }

        if (number != LibraryContract.CurrentFormatVersion)
        {
            _problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"The library contract uses format version {number}, which is not a known format version (this Agni reads version {LibraryContract.CurrentFormatVersion})."));
            return null;
        }

        Unknown(root, "the library contract", TopFields);
        string? library = Text(root, "library", "the library contract");
        IReadOnlyList<LibraryFunction> functions = List(root, "functions", "the library contract", Function);
        IReadOnlyList<LibraryType> types = List(root, "types", "the library contract", Type);
        IReadOnlyList<LibraryInterface> interfaces = List(root, "interfaces", "the library contract", Interface);
        IReadOnlyList<LibraryRule> typeRules = List(root, "typeRules", "the library contract", Rule);
        IReadOnlyList<LibraryRule> keeperRules = List(root, "keeperRules", "the library contract", Rule);
        return library is null ? null : new LibraryContract(library, functions, types, interfaces, typeRules, keeperRules)
        {
            ExternalInterfaces = root.TryGetProperty("externalInterfaces", out _) ? Texts(root, "externalInterfaces", "the library contract") : null,
        };
    }

    private LibraryFunction? Function(JsonElement element, string place)
    {
        if (!IsObject(element, place))
        {
            return null;
        }

        Unknown(element, place, FunctionFields);
        string? name = Text(element, "name", place);
        string? header = Text(element, "header", place);
        IReadOnlyList<string> intent = Texts(element, "intent", place);
        Verdict? verdict = VerdictOf(element, place);
        IReadOnlyList<LibraryPromise> promises = List(element, "promises", place, Promise);
        return name is null || header is null || verdict is null ? null : new LibraryFunction(name, header, intent, promises, verdict.Value);
    }

    private LibraryPromise? Promise(JsonElement element, string place)
    {
        if (!IsObject(element, place))
        {
            return null;
        }

        Unknown(element, place, PromiseFields);
        string? kind = Text(element, "kind", place);
        if (kind is not null and not ("requires" or "ensures"))
        {
            _problems.Add(place + ": kind must be \"requires\" or \"ensures\"; found \"" + kind + "\".");
            kind = null;
        }

        string? text = Text(element, "text", place);
        Verdict? verdict = VerdictOf(element, place);
        int? bound = null;
        if (element.TryGetProperty("bound", out JsonElement boundValue))
        {
            if (boundValue.ValueKind == JsonValueKind.Number && boundValue.TryGetInt32(out int limit) && limit > 0)
            {
                bound = limit;
            }
            else
            {
                _problems.Add(place + ": bound must be a positive whole number; found " + Describe(boundValue) + ".");
            }

            if (verdict is { } given && given != Verdict.Bounded)
            {
                _problems.Add(place + ": bound is only allowed with the verdict Bounded.");
            }
        }

        string? broken = null;
        if (element.TryGetProperty("broken", out JsonElement brokenValue))
        {
            if (brokenValue.ValueKind == JsonValueKind.String)
            {
                broken = brokenValue.GetString();
            }
            else
            {
                _problems.Add(place + ": broken must be a text; found " + Describe(brokenValue) + ".");
            }
        }

        return kind is null || text is null || verdict is null ? null
            : new LibraryPromise(kind, text, verdict.Value) { Bound = bound, Broken = broken };
    }

    private LibraryType? Type(JsonElement element, string place)
    {
        if (!IsObject(element, place))
        {
            return null;
        }

        Unknown(element, place, TypeFields);
        string? kind = Text(element, "kind", place);
        if (kind is not null and not ("record" or "choice" or "range"))
        {
            _problems.Add(place + ": kind must be \"record\", \"choice\" or \"range\"; found \"" + kind + "\".");
            kind = null;
        }

        string? name = Text(element, "name", place);
        string? header = Text(element, "header", place);
        IReadOnlyList<string> members = Texts(element, "members", place);
        List<LibraryFunction> provides = element.TryGetProperty("provides", out _) ? List(element, "provides", place, Function) : [];
        if (provides.Count > 0 && kind != "record")
        {
            _problems.Add(place + ": only a record can list provided interface members.");
        }

        return kind is null || name is null || header is null ? null : new LibraryType(kind, name, header, members) { Provides = provides };
    }

    private LibraryInterface? Interface(JsonElement element, string place)
    {
        if (!IsObject(element, place))
        {
            return null;
        }

        Unknown(element, place, InterfaceFields);
        string? name = Text(element, "name", place);
        string? header = Text(element, "header", place);
        IReadOnlyList<LibraryFunction> members = List(element, "members", place, Function);
        return name is null || header is null ? null : new LibraryInterface(name, header, members);
    }

    private LibraryRule? Rule(JsonElement element, string place)
    {
        if (!IsObject(element, place))
        {
            return null;
        }

        Unknown(element, place, RuleFields);
        string? name = Text(element, "name", place);
        string? text = Text(element, "text", place);
        string? reading = Text(element, "reading", place);
        IReadOnlyList<string> uses = Texts(element, "uses", place);
        return name is null || text is null || reading is null ? null : new LibraryRule(name, text, reading, uses);
    }

    private Verdict? VerdictOf(JsonElement element, string place)
    {
        string? name = Text(element, "verdict", place);
        if (name is null)
        {
            return null;
        }

        if (Verdicts.TryParse(name, out Verdict verdict))
        {
            return verdict;
        }

        _problems.Add(place + ": verdict must be Proved, Bounded, Tested or Guarded; found \"" + name + "\".");
        return null;
    }

    private bool IsObject(JsonElement element, string place)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        _problems.Add(place + " must be an object; found " + Describe(element) + ".");
        return false;
    }

    private void Unknown(JsonElement element, string place, string[] known)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!known.Contains(property.Name, StringComparer.Ordinal))
            {
                _problems.Add(place + ": unknown field \"" + property.Name + "\".");
            }
        }
    }

    private string? Text(JsonElement element, string field, string place)
    {
        if (!element.TryGetProperty(field, out JsonElement value))
        {
            _problems.Add(place + ": missing field \"" + field + "\".");
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            _problems.Add(place + ": " + field + " must be a text; found " + Describe(value) + ".");
            return null;
        }

        return value.GetString();
    }

    private List<string> Texts(JsonElement element, string field, string place) =>
        List(element, field, place, (item, at) =>
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                return item.GetString();
            }

            _problems.Add(at + " must be a text; found " + Describe(item) + ".");
            return null;
        });

    private List<T> List<T>(JsonElement element, string field, string place, Func<JsonElement, string, T?> read)
        where T : class
    {
        var items = new List<T>();
        if (!element.TryGetProperty(field, out JsonElement value))
        {
            _problems.Add(place + ": missing field \"" + field + "\".");
            return items;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            _problems.Add(place + ": " + field + " must be a list; found " + Describe(value) + ".");
            return items;
        }

        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            string at = string.Create(CultureInfo.InvariantCulture, $"{(place == "the library contract" ? string.Empty : place + ".")}{field}[{index}]");
            if (read(item, at) is { } entry)
            {
                items.Add(entry);
            }

            index++;
        }

        return items;
    }

    private static string Describe(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "a list",
        JsonValueKind.String => "a text",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "true or false",
        JsonValueKind.Null => "null",
        _ => "nothing",
    };
}
