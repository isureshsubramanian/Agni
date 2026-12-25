using System.Text.Json;

namespace Agni.Web;

internal static class JsonBodyReader
{
    public const int MostProblems = 20;

    public const int MostDepth = 32;

    public const int MostFields = 200;

    public static object? Read(byte[] data, ValueShape shape, RouteLimits limits, List<InputProblem> problems)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = MostDepth, AllowDuplicateProperties = true });
            return Read(shape, document.RootElement, string.Empty, problems, limits);
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            throw new WebFailureException(400, "not-json", "The body is not JSON");
        }
    }

    private static object? Read(ValueShape shape, JsonElement element, string at, List<InputProblem> problems, RouteLimits limits)
    {
        if (problems.Count >= MostProblems)
        {
            return null;
        }

        string place = at.Length == 0 ? "body" : at;
        if (element.ValueKind == JsonValueKind.Null)
        {
            return shape.Optional ? null : ValueReader.Bad(problems, place, "is missing");
        }

        if (shape.ListOf is not null)
        {
            return ReadList(shape.ListOf, element, at, place, problems, limits);
        }

        if (shape.Record is not null)
        {
            return ReadRecord(shape.Record, element, at, place, problems, limits);
        }

        switch (shape.Kind)
        {
            case ValueKind.WholeNumber:
                bool whole = element.ValueKind == JsonValueKind.Number && element.GetRawText().AsSpan().IndexOfAny('.', 'e', 'E') < 0
                    && element.TryGetInt64(out long number) && Math.Abs((double)number) <= 9007199254740991;
                return whole ? ValueReader.InRange(shape, element.GetInt64(), place, problems) : ValueReader.Bad(problems, place, "must be a whole number");
            case ValueKind.Number:
                return element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double value) && double.IsFinite(value)
                    ? value
                    : ValueReader.Bad(problems, place, "must be a number");
            case ValueKind.Bool:
                return element.ValueKind is JsonValueKind.True or JsonValueKind.False ? element.GetBoolean() : ValueReader.Bad(problems, place, "must be true or false");
            default:
                if (element.ValueKind != JsonValueKind.String)
                {
                    return ValueReader.Bad(problems, place, "must be a text");
                }

                string text;
                try
                {
                    text = element.GetString()!;
                }
                catch (InvalidOperationException)
                {
                    return ValueReader.Bad(problems, place, "is not a clear text");
                }

                return ValueReader.Read(shape, text, place, problems);
        }
    }

    private static object? ReadList(ValueShape item, JsonElement element, string at, string place, List<InputProblem> problems, RouteLimits limits)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return ValueReader.Bad(problems, place, "must be a list");
        }

        if (element.GetArrayLength() > limits.Items)
        {
            return ValueReader.Bad(problems, place, "has more than " + limits.Items + " items");
        }

        var list = new List<object?>();
        int index = 0;
        foreach (JsonElement part in element.EnumerateArray())
        {
            list.Add(Read(item, part, at + "[" + index + "]", problems, limits));
            index++;
        }

        return list;
    }

    private static object? ReadRecord(IReadOnlyDictionary<string, ValueShape> fields, JsonElement element, string at, string place, List<InputProblem> problems, RouteLimits limits)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return ValueReader.Bad(problems, place, "must be an object");
        }

        var record = new Dictionary<string, object?>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (++count > MostFields)
            {
                return ValueReader.Bad(problems, place, "has too many fields");
            }

            if (!seen.Add(property.Name))
            {
                problems.Add(new InputProblem(Inside(at, FieldName.Shown(property.Name)), "is given twice"));
                continue;
            }

            if (fields.TryGetValue(property.Name, out ValueShape? fieldShape))
            {
                record[property.Name] = Read(fieldShape, property.Value, Inside(at, property.Name), problems, limits);
            }
            else
            {
                problems.Add(new InputProblem(Inside(at, FieldName.Shown(property.Name)), "is not known"));
            }

            if (problems.Count >= MostProblems)
            {
                return null;
            }
        }

        foreach ((string name, ValueShape fieldShape) in fields)
        {
            if (seen.Contains(name))
            {
                continue;
            }

            if (fieldShape.Optional)
            {
                record[name] = null;
            }
            else
            {
                problems.Add(new InputProblem(Inside(at, name), "is missing"));
            }
        }

        return record;
    }

    private static string Inside(string at, string name) => at.Length == 0 ? name : at + "." + name;
}
