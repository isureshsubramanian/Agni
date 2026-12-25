using System.Data.Common;

namespace Agni.Runtime;

public sealed partial class AgniDatabase
{
    private async Task<DatabaseAnswer> ReadRows(DbCommand command, IReadOnlyList<string> columns, long most, bool changes, CancellationToken stop)
    {
        await using DbDataReader reader = await BusyDatabase.Wait(() => command.ExecuteReaderAsync(stop), stop).ConfigureAwait(false);
        var fields = new (string Name, string Type, bool Optional, int Place)[columns.Count];
        var places = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (!places.TryAdd(reader.GetName(i), i))
            {
                Cancel(command);
                return Failure(StructureChanged());
            }
        }

        for (int i = 0; i < columns.Count; i++)
        {
            int colon = columns[i].LastIndexOf(':');
            if (colon <= 0 || !places.Remove(columns[i][..colon], out int place))
            {
                Cancel(command);
                return Failure(StructureChanged());
            }

            string type = columns[i][(colon + 1)..];
            bool optional = type.EndsWith('?');
            type = optional ? type[..^1] : type;
            if (type is not ("Int" or "Float" or "Bool" or "Text") && !DatabaseDays.Holds(type))
            {
                Cancel(command);
                return Failure(StructureChanged());
            }

            fields[i] = (columns[i][..colon], type, optional, place);
        }

        if (places.Count != 0)
        {
            Cancel(command);
            return Failure(StructureChanged());
        }

        List<object?[]> rows = [];
        while (await reader.ReadAsync(stop).ConfigureAwait(false))
        {
            if (rows.Count >= most)
            {
                Cancel(command);
                return TooMany(changes);
            }

            object?[] row = new object?[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                (string name, string type, bool optional, int place) = fields[i];
                object? value;
                try
                {
                    value = ReadValue(reader.GetValue(place), type, optional);
                }
                catch (Exception error) when (error is InvalidCastException or OverflowException or FormatException)
                {
                    Cancel(command);
                    return Failure(new("BadRow", $"row {rows.Count + 1}, column {name}: use a value that fits the field."));
                }

                row[i] = value;
            }

            rows.Add(row);
        }

        while (await reader.NextResultAsync(stop).ConfigureAwait(false))
        {
        }

        return new() { Rows = rows, Changed = changes ? rows.Count : 0 };
    }

    private object? ReadValue(object value, string type, bool optional)
    {
        if (value is DBNull && optional)
        {
            return null;
        }

        return type switch
        {
            "Int" when value is long number => number,
            "Int" when Engine != "sqlite" && value is int number => (long)number,
            "Int" when Engine != "sqlite" && value is short number => (long)number,
            "Int" when Engine != "sqlite" && value is byte number => (long)number,
            "Float" when value is double number => number,
            "Float" when value is float number => (double)number,
            "Float" when Engine == "sqlite" && value is long number && number is >= -(1L << 53) and <= (1L << 53) => (double)number,
            "Bool" when Engine == "sqlite" && value is long number && number is 0 or 1 => number == 1,
            "Bool" when Engine != "sqlite" && value is bool flag => flag,
            "Text" when value is string text && WholeCharacters(text) => text,
            _ when DatabaseDays.Holds(type) => DatabaseDays.Read(value, type),
            _ => throw new InvalidCastException(),
        };
    }

    private static void Cancel(DbCommand command)
    {
        try
        {
            command.Cancel();
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
        }
    }
}
