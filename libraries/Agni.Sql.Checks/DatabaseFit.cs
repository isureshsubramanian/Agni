using Agni.CheckedText;

namespace Agni.Sql.Checks;

public static class DatabaseFit
{
    public static string? Problem(DescribedCommand command, DatabaseEngine engine, IReadOnlyList<string> values, IReadOnlyList<TextField>? fields) =>
        Problem(command, SqlRules.For(engine), values, fields);

    internal static string? Problem(DescribedCommand command, SqlRules rules, IReadOnlyList<string> values, IReadOnlyList<TextField>? fields)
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
            string? wanted = Holds(rules, command.Values[i], writing: true);
            if (wanted is not null && wanted != actual)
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
            TextField? field = fields.FirstOrDefault(f => f.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                return $"The command returns the column {column.Name}, but the record has no matching field. Add the field, or leave the column out.";
            }

            string? wanted = Holds(rules, column.Type, writing: false);
            string actual = field.Type.TrimEnd('?');
            if (wanted is not null && !rules.ReadsAs(wanted, actual))
            {
                return wanted.Length == 0
                    ? $"The column {column.Name} has the database type {column.Type}, which Agni cannot hold exactly. Convert it in the command, for example with cast."
                    : $"The column {column.Name} holds {wanted}, but its field is {actual}.";
            }

            if (column.MayBeEmpty && !field.Type.EndsWith('?'))
            {
                return $"The column {column.Name} may be empty, but its field cannot be. Add ? to the field type, as in {field.Type}?, or give a value for the empty case in the command, as in {rules.EmptyAlternative}(..., {(field.Type == "Text" ? "''" : "0")}).";
            }
        }

        return fields.FirstOrDefault(field => !names.Contains(field.Name)) is { } missing
            ? $"The record has the field {missing.Name}, but the command returns no matching column."
            : null;
    }

    private static string? Holds(SqlRules rules, string type, bool writing)
    {
        string bare = type.Split('(')[0].Trim().ToLowerInvariant();
        return bare.Length == 0 || bare == "unknown" ? null : rules.Holds(bare, writing);
    }
}
