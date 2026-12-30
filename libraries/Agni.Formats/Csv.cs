using System.Globalization;
using System.Text;

namespace Agni.Formats;

public static class Csv
{
    public const int MaxCharacters = 1_048_576;
    public const int MaxDataRows = 10_000;
    public const int MaxCells = 65_536;

    public static DataResult<IReadOnlyList<DataRow>> Read(string? input, ReadOnlySpan<DataField> schema,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(input) || input.Length > MaxCharacters)
        {
            return new(new DataProblem(string.IsNullOrEmpty(input) ? DataError.InvalidInput : DataError.LimitExceeded, 0, 0));
        }

        if (Fields.Validate(schema, out DataField[] fields) is { } problem)
        {
            return new(problem);
        }

        var rows = new List<DataRow>();
        int at = 0;
        for (int row = 1; at < input.Length; row++)
        {
            if (row > MaxDataRows + 1 || row * fields.Length > MaxCells)
            {
                return new(new DataProblem(DataError.LimitExceeded, row, 1));
            }

            var values = row == 1 ? null : new DataRow();
            for (int col = 1; col <= fields.Length; col++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DataField field = fields[col - 1];
                if (ReadCell(input, ref at, out string cell) is { } error)
                {
                    return new(new DataProblem(error, row, col, field.Name));
                }

                if (values is null)
                {
                    if (cell != field.Name)
                    {
                        return new(new DataProblem(DataError.HeaderMismatch, row, col, field.Name));
                    }
                }
                else if (cell.Length == 0)
                {
                    if (field.Required)
                    {
                        return new(new DataProblem(DataError.MissingField, row, col, field.Name));
                    }
                }
                else if (values.Add(field, cell, row, col) is { } invalid)
                {
                    return new(invalid);
                }

                bool comma = at < input.Length && input[at] == ',';
                if (comma != (col < fields.Length))
                {
                    return new(new DataProblem(DataError.ColumnCount, row, col + 1));
                }

                if (comma)
                {
                    at++;
                }
            }

            if (at < input.Length && input[at++] == '\r' && (at == input.Length || input[at++] != '\n'))
            {
                return new(new DataProblem(DataError.Malformed, row, fields.Length));
            }

            if (values is not null)
            {
                rows.Add(values);
            }
        }

        return new(rows.AsReadOnly());
    }

    private static DataError? ReadCell(ReadOnlySpan<char> input, ref int at, out string cell)
    {
        if (at < input.Length && input[at] == '"')
        {
            if (Fields.Quoted(input, ref at, out cell) is { } issue)
            {
                return issue;
            }

            return at == input.Length || Separator(input[at]) ? null : DataError.Malformed;
        }

        cell = string.Empty;
        int start = at;
        while (at < input.Length && !Separator(input[at]))
        {
            if (input[at] == '"')
            {
                return DataError.Malformed;
            }

            if (at - start == Fields.MaxCell)
            {
                return DataError.LimitExceeded;
            }

            at++;
        }

        cell = input[start..at].ToString();
        return null;
    }

    private static bool Separator(char c) => c is ',' or '\r' or '\n';

    public static DataResult<string> ForSpreadsheet(ReadOnlySpan<string[]> rows, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rows.IsEmpty || rows[0] is not { Length: > 0 } header)
        {
            return new(new DataProblem(DataError.InvalidInput, 0, 0));
        }

        int width = header.Length;
        if (width > Fields.MaxColumns || rows.Length > MaxDataRows + 1 || width * rows.Length > MaxCells)
        {
            return new(new DataProblem(DataError.LimitExceeded, 0, 0));
        }

        var output = new StringBuilder();
        for (int i = 0; i < rows.Length; i++)
        {
            string[] row = rows[i];
            if (row is null || row.Length != width)
            {
                return new(new DataProblem(DataError.ColumnCount, i + 1, Math.Min(row?.Length ?? 0, width) + 1));
            }

            for (int j = 0; j < width; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string cell = row[j];
                if (cell is null || cell.Length > Fields.MaxCell || !Fields.ValidText(cell))
                {
                    return new(new DataProblem(cell?.Length > Fields.MaxCell ? DataError.LimitExceeded : DataError.InvalidValue, i + 1, j + 1));
                }

                bool prefix = NeedsPrefix(cell);
                int length = cell.Length + cell.AsSpan().Count('"') + (prefix ? 1 : 0) + 2 + (j == width - 1 ? 2 : 1);
                if (length > MaxCharacters - output.Length)
                {
                    return new(new DataProblem(DataError.LimitExceeded, i + 1, j + 1));
                }

                output.Append('"');
                if (prefix)
                {
                    output.Append('\'');
                }

                output.Append(cell.Replace("\"", "\"\"", StringComparison.Ordinal));
                output.Append('"').Append(j == width - 1 ? "\r\n" : ",");
            }
        }

        return new(output.ToString());
    }

    private static bool NeedsPrefix(string cell)
    {
        foreach (char c in cell)
        {
            if (c is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '＝' or '＋' or '－' or '＠')
            {
                return true;
            }

            if (!char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                return false;
            }
        }

        return false;
    }
}
