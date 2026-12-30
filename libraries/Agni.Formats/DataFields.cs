using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Agni.Formats;

public enum DataKind { Text, Whole, Boolean }

public readonly record struct DataField(string Name, DataKind Kind, bool Required = true,
    int MaxLength = 4096, long Minimum = long.MinValue, long Maximum = long.MaxValue);

public enum DataError
{
    InvalidSchema, InvalidInput, LimitExceeded, Malformed, UnknownField, DuplicateField,
    MissingField, HeaderMismatch, ColumnCount, InvalidValue, OutOfRange,
}

public sealed record DataProblem(DataError Kind, int Row, int Column, string? Field = null);

public sealed class DataResult<T> where T : class
{
    internal DataResult(T value) => Value = value;

    internal DataResult(DataProblem error) => Error = error;

    public T? Value { get; }

    public DataProblem? Error { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool Success => Value is not null;
}

public sealed class FieldValue
{
    internal FieldValue(string text) => Text = text;
    internal FieldValue(long whole) => Whole = whole;
    internal FieldValue(bool boolean) => Boolean = boolean;

    public string? Text { get; }
    public long? Whole { get; }
    public bool? Boolean { get; }
}

public sealed class DataRow
{
    private readonly Dictionary<string, FieldValue> values = new(StringComparer.Ordinal);

    internal DataRow() { }

    public FieldValue this[string name] => values[name];

    public bool TryGetValue(string name, [NotNullWhen(true)] out FieldValue? value) => values.TryGetValue(name, out value);

    internal DataProblem? Add(DataField field, string text, int row, int column)
    {
        if (text.Length > field.MaxLength)
        {
            return new(DataError.LimitExceeded, row, column, field.Name);
        }

        if (!Fields.ValidText(text))
        {
            return new(DataError.InvalidValue, row, column, field.Name);
        }

        FieldValue value;
        switch (field.Kind)
        {
            case DataKind.Text:
                value = new(text);
                break;
            case DataKind.Whole:
                ReadOnlySpan<char> digits = text.StartsWith('-') ? text.AsSpan(1) : text.AsSpan();
                if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
                {
                    return new(DataError.InvalidValue, row, column, field.Name);
                }

                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)
                    || number < field.Minimum || number > field.Maximum)
                {
                    return new(DataError.OutOfRange, row, column, field.Name);
                }

                value = new(number);
                break;
            case DataKind.Boolean when text is "true" or "false" or "yes" or "no":
                value = new(text is "true" or "yes");
                break;
            default:
                return new(DataError.InvalidValue, row, column, field.Name);
        }

        return values.TryAdd(field.Name, value) ? null : new(DataError.DuplicateField, row, column, field.Name);
    }
}

internal static class Fields
{
    internal const int MaxColumns = 64;
    internal const int MaxCell = 4096;

    internal static DataProblem? Validate(ReadOnlySpan<DataField> schema, out DataField[] fields)
    {
        fields = [];
        if (schema.Length is 0 or > MaxColumns)
        {
            return new(DataError.InvalidSchema, 0, 0);
        }

        fields = schema.ToArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < fields.Length; i++)
        {
            DataField field = fields[i];
            string key = field.Name;
            if (key is not { Length: > 0 and <= 64 } || char.IsAsciiDigit(key[0]) || key[0] == '-'
                || !key.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
                || !names.Add(key) || !Enum.IsDefined(field.Kind) || field.MaxLength is < 1 or > MaxCell
                || field.Minimum > field.Maximum
                || field.Kind != DataKind.Whole && (field.Minimum != long.MinValue || field.Maximum != long.MaxValue))
            {
                return new(DataError.InvalidSchema, 0, i + 1);
            }
        }

        return null;
    }

    internal static bool ValidText(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsSurrogate(c))
            {
                if (i + 1 == text.Length || !char.IsSurrogatePair(c, text[++i]))
                {
                    return false;
                }
            }
            else if (char.IsControl(c) && c is not ('\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    internal static DataError? Quoted(ReadOnlySpan<char> text, ref int at, out string value)
    {
        value = string.Empty;
        int start = ++at;
        int length = 0;
        bool escaped = false;
        while (at < text.Length)
        {
            if (text[at++] == '"')
            {
                if (at == text.Length || text[at] != '"')
                {
                    value = text[start..(at - 1)].ToString();
                    if (escaped)
                    {
                        value = value.Replace("\"\"", "\"", StringComparison.Ordinal);
                    }

                    return null;
                }

                at++;
                escaped = true;
            }

            if (++length > MaxCell)
            {
                return DataError.LimitExceeded;
            }
        }

        return DataError.Malformed;
    }
}
