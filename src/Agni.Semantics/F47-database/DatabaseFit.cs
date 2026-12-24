namespace Agni.Semantics;

public static class DatabaseFit
{
    public static string? Problem(DescribedCommand command, DatabaseEngine engine, IReadOnlyList<string> values, IReadOnlyList<DatabaseField>? fields)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (int i = 0; i < values.Count && i < command.Values.Count; i++)
        {
            string actual = values[i].TrimEnd('?') switch
            {
                "List<Int>" => "Int",
                "List<Text>" => "Text",
                var scalar => scalar,
            };
            string? wanted = Holds(engine, command.Values[i], writing: true);
            if (wanted is not null && wanted != actual)
            {
                return wanted.Length == 0
                    ? "The database cannot take this value type exactly. Use a database type Agni can write."
                    : $"Use {wanted} for the value or list element to match the database type.";
            }
        }

        if (fields is null)
        {
            return null;
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (DescribedColumn column in command.Columns)
        {
            if (!names.Add(column.Name))
            {
                return "Give each returned column a different name.";
            }
        }

        foreach (DescribedColumn column in command.Columns)
        {
            DatabaseField? field = fields.FirstOrDefault(f => f.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                return "Add a matching field for each returned column.";
            }

            string? wanted = Holds(engine, column.Type, writing: false);
            string actual = field.Type.TrimEnd('?');
            if (wanted is not null && wanted != actual && !(engine == DatabaseEngine.Sqlite && wanted == "Int" && actual == "Bool"))
            {
                return wanted.Length == 0
                    ? "Convert the returned column to a type Agni can hold exactly."
                    : $"Use {wanted} for the field to match the returned column type.";
            }

            if (column.MayBeEmpty && !field.Type.EndsWith('?'))
            {
                return "Add ? to the field type for the column that may be empty.";
            }
        }

        return fields.Any(field => !names.Contains(field.Name)) ? "Return a matching column for each field." : null;
    }

    private static string? Holds(DatabaseEngine engine, string type, bool writing)
    {
        string bare = type.Split('(')[0].Trim().ToLowerInvariant();
        return engine switch
        {
            _ when bare.Length == 0 || bare == "unknown" => null,
            DatabaseEngine.Sqlite => bare.Contains("int", StringComparison.Ordinal) ? "Int"
                : bare.Contains("char", StringComparison.Ordinal) || bare.Contains("text", StringComparison.Ordinal) || bare.Contains("clob", StringComparison.Ordinal) ? "Text"
                : bare.Contains("real", StringComparison.Ordinal) || bare.Contains("floa", StringComparison.Ordinal) || bare.Contains("doub", StringComparison.Ordinal) ? "Float"
                : bare.StartsWith("bool", StringComparison.Ordinal) ? "Bool" : null,
            DatabaseEngine.Postgres => bare switch
            {
                "smallint" or "integer" or "bigint" => "Int",
                "double precision" => "Float",
                "real" => writing ? "" : "Float",
                "boolean" => "Bool",
                "text" or "character varying" => "Text",
                _ => "",
            },
            _ => bare switch
            {
                "tinyint" or "smallint" or "int" or "bigint" => "Int",
                "float" => "Float",
                "real" => writing ? "" : "Float",
                "bit" => "Bool",
                "nvarchar" => "Text",
                "varchar" => writing ? "" : "Text",
                _ => "",
            },
        };
    }
}
