using System.Data;
using System.Data.Common;

namespace Agni.Runtime;

public sealed partial class AgniDatabase
{
    private string RecordSql => $"insert into agni_changes (at_ms, command, rows_changed, changed_by) values ({string.Join(", ", Enumerable.Range(1, 4).Select(session.Driver.Marker))})";

    private async Task<DatabaseAnswer> Execute(DbConnection connection, DbTransaction? transaction, DatabaseCommand command,
        DatabaseValues values, long most, bool reads, bool changes, bool many, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (most < 0)
        {
            return Failure(new("BadValue", "Use a nonnegative row limit."));
        }

        DatabaseAnswer answer;
        if (many)
        {
            for (int i = 0; i < values.Rows.Count; i++)
            {
                if (CheckValues(values.Rows[i]) is { } bad)
                {
                    return Failure(new(bad.Kind, $"Line {i + 1}. {bad.Message}"));
                }
            }

            long changed = await Many(connection, transaction!, command, values.Rows, most, stop).ConfigureAwait(false);
            answer = changed > most ? TooMany(changes: true) : new() { Changed = changed };
        }
        else
        {
            if (CheckValues(values.Row) is { } bad)
            {
                return Failure(bad);
            }

            await using DbCommand work = Prepare(connection, transaction, command.Sent);
            AddValues(work.Parameters, values.Row);
            if (reads)
            {
                answer = await ReadRows(work, command.Columns, most, changes, stop).ConfigureAwait(false);
            }
            else
            {
                long changed = await ExecuteCount(work, stop).ConfigureAwait(false);
                answer = changed > most ? TooMany(changes: true) : new() { Changed = changed };
            }
        }

        if (changes && !answer.Failed)
        {
            IReadOnlyList<object?> record = [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), command.Written, answer.Changed, user];
            if (CheckValues(record) is { } bad)
            {
                return Failure(bad);
            }

            await using DbCommand audit = Prepare(connection, transaction, RecordSql);
            AddValues(audit.Parameters, record);
            await BusyDatabase.Wait(() => audit.ExecuteNonQueryAsync(stop), stop).ConfigureAwait(false);
        }

        if (!answer.Failed)
        {
            stop.ThrowIfCancellationRequested();
        }

        return answer;
    }

    private DbCommand Prepare(DbConnection connection, DbTransaction? transaction, string sent)
    {
        DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sent;
        command.CommandTimeout = Engine == "sqlite" ? BusyDatabase.DriverSeconds : seconds;
        return command;
    }

    private void AddValues(DbParameterCollection parameters, IReadOnlyList<object?> values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            parameters.Add(session.Driver.Parameter($"@p{i + 1}", values[i]));
        }
    }

    private async Task<long> ExecuteCount(DbCommand command, CancellationToken stop)
    {
        if (Engine != "sqlserver")
        {
            return Changed(await BusyDatabase.Wait(() => command.ExecuteNonQueryAsync(stop), stop).ConfigureAwait(false));
        }

        string sent = command.CommandText;
        command.CommandText = sent + "; set @agni_rows = @@rowcount;";
        DbParameter rows = session.Driver.Parameter("@agni_rows", null);
        rows.DbType = DbType.Int64;
        rows.Direction = ParameterDirection.Output;
        command.Parameters.Add(rows);
        try
        {
            await command.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
            return Changed(rows.Value is long count ? count : -1);
        }
        finally
        {
            command.Parameters.Remove(rows);
            command.CommandText = sent;
        }
    }

    private static long Changed(long count) => count >= 0 ? count
        : throw DatabaseErrors.Stop("Other", "The database could not count the changed rows. Check the command.");

    private static DatabaseAnswer TooMany(bool changes) => Failure(new("TooManyRows", changes
        ? "Too many rows would change. Narrow the command or raise the row limit."
        : "Too many rows matched. Narrow the command or raise the row limit."));

    private DatabaseFailure? CheckValues(IReadOnlyList<object?> values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            string? problem = ValueProblem(values[i]);
            if (problem is not null)
            {
                return new("BadValue", $"Value {i + 1} {problem}");
            }
        }

        return null;
    }

    private string? ValueProblem(object? value) => value switch
    {
        string text when !WholeCharacters(text) => "has a damaged character. Use valid text.",
        string text when text.Contains('\0', StringComparison.Ordinal) => "has a null character. Remove it.",
        double number when Engine != "postgresql" && !double.IsFinite(number) => "needs to be a finite number.",
        string[] list => list.Select(ValueProblem).FirstOrDefault(static problem => problem is not null),
        _ => null,
    };

    private static bool WholeCharacters(string text)
    {
        ReadOnlySpan<char> rest = text;
        int at = rest.IndexOfAnyInRange('\uD800', '\uDFFF');
        while (at >= 0)
        {
            if (at + 1 == rest.Length || !char.IsSurrogatePair(rest[at], rest[at + 1]))
            {
                return false;
            }

            rest = rest[(at + 2)..];
            at = rest.IndexOfAnyInRange('\uD800', '\uDFFF');
        }

        return true;
    }
}
