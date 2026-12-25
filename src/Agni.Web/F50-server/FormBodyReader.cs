namespace Agni.Web;

internal static class FormBodyReader
{
    public const int MostFields = 100;

    public static Dictionary<string, object?> Read(string text, ValueShape shape, List<InputProblem> problems)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text.Length > 0)
        {
            foreach (string pair in text.Split('&'))
            {
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                string name = Decode(equals < 0 ? pair : pair[..equals]);
                string value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
                if (fields.Count >= MostFields)
                {
                    throw new WebFailureException(400, "too-many-fields", "The form has too many fields");
                }

                if (!fields.TryAdd(name, value))
                {
                    problems.Add(new InputProblem(FieldName.Shown(name), "is given twice"));
                }
            }
        }

        var record = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string name, ValueShape fieldShape) in shape.Record ?? new Dictionary<string, ValueShape>())
        {
            if (fields.Remove(name, out string? value))
            {
                record[name] = ValueReader.Read(fieldShape, value, name, problems);
            }
            else if (fieldShape.Optional)
            {
                record[name] = null;
            }
            else
            {
                problems.Add(new InputProblem(name, "is missing"));
            }
        }

        problems.AddRange(fields.Keys.Select(static name => new InputProblem(FieldName.Shown(name), "is not known")));
        return record;
    }

    private static string Decode(string text) =>
        PercentText.TryDecode(text, plusIsSpace: true, out string? decoded) ? decoded : throw new WebFailureException(400, "bad-text", "The form is not clear");
}
