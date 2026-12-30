namespace Agni.Formats;

public static class Settings
{
    public const int MaxCharacters = 65536;

    public static DataResult<DataRow> Read(string? input, ReadOnlySpan<DataField> schema,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input is null || input.Length > MaxCharacters)
        {
            return new(new DataProblem(input is null ? DataError.InvalidInput : DataError.LimitExceeded, 0, 0));
        }

        if (Fields.Validate(schema, out DataField[] fields) is { } problem)
        {
            return new(problem);
        }

        var declared = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        var keys = declared.GetAlternateLookup<ReadOnlySpan<char>>();
        var values = new DataRow();
        ReadOnlySpan<char> rest = input;
        for (int row = 1; !rest.IsEmpty; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = rest.IndexOf('\n');
            ReadOnlySpan<char> line = end < 0 ? rest : rest[..end];
            rest = end < 0 ? [] : rest[(end + 1)..];
            if (end >= 0 && line.EndsWith("\r", StringComparison.Ordinal))
            {
                line = line[..^1];
            }

            int cr = line.IndexOf('\r');
            if (cr >= 0)
            {
                return new(new DataProblem(DataError.Malformed, row, cr + 1));
            }

            ReadOnlySpan<char> trimmed = line.TrimStart(" \t");
            if (trimmed.IsEmpty)
            {
                continue;
            }

            int column = line.Length - trimmed.Length + 1;
            int equals = trimmed.IndexOf('=');
            if (equals <= 0)
            {
                return new(new DataProblem(DataError.Malformed, row, column));
            }

            ReadOnlySpan<char> key = trimmed[..equals].TrimEnd(" \t");
            if (!keys.TryGetValue(key, out DataField field))
            {
                return new(new DataProblem(DataError.UnknownField, row, column));
            }

            if (values.TryGetValue(field.Name, out _))
            {
                return new(new DataProblem(DataError.DuplicateField, row, column, field.Name));
            }

            ReadOnlySpan<char> raw = trimmed[(equals + 1)..].TrimStart(" \t");
            column = line.Length - raw.Length + 1;
            raw = raw.TrimEnd(" \t");
            string value;
            if (field.Kind == DataKind.Text)
            {
                if (raw.IsEmpty || raw[0] != '"')
                {
                    return new(new DataProblem(DataError.Malformed, row, column, field.Name));
                }

                int at = 0;
                var error = Fields.Quoted(raw, ref at, out value);
                if (error.HasValue || at != raw.Length)
                {
                    return new(new DataProblem(error ?? DataError.Malformed, row, column, field.Name));
                }
            }
            else
            {
                if (raw.Length > field.MaxLength)
                {
                    return new(new DataProblem(DataError.LimitExceeded, row, column, field.Name));
                }

                value = raw.ToString();
            }

            if (values.Add(field, value, row, column) is { } invalid)
            {
                return new(invalid);
            }
        }

        foreach (DataField field in fields)
        {
            if (field.Required && !values.TryGetValue(field.Name, out _))
            {
                return new(new DataProblem(DataError.MissingField, 0, 0, field.Name));
            }
        }

        return new(values);
    }
}
