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
            if (wanted is not null && !DatabaseWebValues.Fits(wanted, actual))
            {
                return wanted.Length == 0
                    ? $"Value {i + 1} goes to the database type {command.Values[i]}, which Agni cannot write exactly. Compare or store it as another type in the command, for example with cast."
                    : $"Value {i + 1} is {(values[i].StartsWith("List<", StringComparison.Ordinal) ? "a list of " + actual : actual)}, but the database expects {wanted}.";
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
                return $"Two returned columns are named {column.Name}. Give each a different name with as.";
            }
        }

        foreach (DescribedColumn column in command.Columns)
        {
            DatabaseField? field = fields.FirstOrDefault(f => f.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                return $"The command returns the column {column.Name}, but the record has no matching field. Add the field, or leave the column out.";
            }

            string? wanted = Holds(engine, column.Type, writing: false);
            string actual = field.Type.TrimEnd('?');
            if (wanted is not null && !DatabaseWebValues.Fits(wanted, actual) && !(engine == DatabaseEngine.Sqlite && wanted == "Int" && actual == "Bool"))
            {
                return wanted.Length == 0
                    ? $"The column {column.Name} has the database type {column.Type}, which Agni cannot hold exactly. Convert it in the command, for example with cast."
                    : $"The column {column.Name} holds {wanted}, but its field is {actual}.";
            }

            if (column.MayBeEmpty && !field.Type.EndsWith('?'))
            {
                return $"The column {column.Name} may be empty, but its field cannot be. Add ? to the field type, as in {field.Type}?, or give a value for the empty case in the command, as in {(engine == DatabaseEngine.SqlServer ? "isnull" : "coalesce")}(..., {(field.Type == "Text" ? "''" : "0")}).";
            }
        }

        return fields.FirstOrDefault(field => !names.Contains(field.Name)) is { } missing
            ? $"The record has the field {missing.Name}, but the command returns no matching column."
            : null;
    }

    internal static string? Holds(DatabaseEngine engine, string type, bool writing)
    {
        string bare = type.Split('(')[0].Trim().ToLowerInvariant();
        return engine switch
        {
            _ when bare.Length == 0 || bare == "unknown" => null,
            _ when DatabaseWebValues.OwnType(engine, bare) is { } own && (!writing || engine == DatabaseEngine.SqlServer) => own,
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
