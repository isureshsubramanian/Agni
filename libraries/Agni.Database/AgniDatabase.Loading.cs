using System.Data;
using System.Data.Common;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Database;

public sealed partial class AgniDatabase
{
    private async Task<long> Many(DbConnection connection, DbTransaction transaction, LibraryCommand command,
        IReadOnlyList<object?[]> rows, long most, CancellationToken stop)
    {
        if (Engine != "sqlite" && command.InsertTable is { } table && CanLoad(rows, command.InsertColumns.Count))
        {
            if (Engine == "postgresql")
            {
                return await LoadPostgres(connection, transaction, table, command.InsertColumns, rows, most, stop).ConfigureAwait(false);
            }

            if (connection.GetType().Assembly.GetType("Microsoft.Data.SqlClient.SqlBulkCopy") is { } copy
                && copy.GetProperty("RowsCopied64") is { } count
                && !await FillsIdentity(connection, transaction, table, command.InsertColumns, stop).ConfigureAwait(false))
            {
                return await LoadServer(connection, transaction, table, command.InsertColumns, rows, copy, count, stop).ConfigureAwait(false);
            }
        }

        if (Engine == "postgresql" && connection.CanCreateBatch)
        {
            return await ManyBatched(connection, transaction, command.Sent, rows, most, stop).ConfigureAwait(false);
        }

        await using DbCommand work = Prepare(connection, transaction, command.Sent);
        long changed = 0;
        foreach (object?[] row in rows)
        {
            stop.ThrowIfCancellationRequested();
            work.Parameters.Clear();
            AddValues(work.Parameters, row);
            changed += await ExecuteCount(work, stop).ConfigureAwait(false);
            if (changed > most)
            {
                break;
            }
        }

        return changed;
    }

    private async Task<bool> FillsIdentity(DbConnection connection, DbTransaction transaction, string table, IReadOnlyList<string> columns, CancellationToken stop)
    {
        await using DbCommand ask = Prepare(connection, transaction, "select name from sys.identity_columns where object_id = object_id(@p1)");
        ask.Parameters.Add(session.Driver.Parameter("@p1", table));
        return await ask.ExecuteScalarAsync(stop).ConfigureAwait(false) is string identity
            && columns.Any(column => column.Trim('[', ']', '"').Equals(identity, StringComparison.OrdinalIgnoreCase));
    }

    private static bool CanLoad(IReadOnlyList<object?[]> rows, int columns)
    {
        if (rows.Count < 100 || columns == 0 || rows.Any(row => row.Length != columns))
        {
            return false;
        }

        for (int c = 0; c < columns; c++)
        {
            Type? type = null;
            foreach (object?[] row in rows)
            {
                if (row[c] is { } value)
                {
                    if (value is not (long or double or bool or string) || type is not null && type != value.GetType())
                    {
                        return false;
                    }

                    type = value.GetType();
                }
            }

            if (type is null)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<long> ManyBatched(DbConnection connection, DbTransaction transaction, string sent,
        IReadOnlyList<object?[]> rows, long most, CancellationToken stop)
    {
        const int batchSize = 1000;
        long changed = 0;
        for (int start = 0; start < rows.Count && changed <= most;)
        {
            int size = Math.Min(batchSize, rows.Count - start);
            await using DbBatch batch = connection.CreateBatch();
            batch.Transaction = transaction;
            batch.Timeout = seconds;
            for (int i = start; i < start + size; i++)
            {
                DbBatchCommand one = batch.CreateBatchCommand();
                one.CommandText = sent;
                AddValues(one.Parameters, rows[i]);
                batch.BatchCommands.Add(one);
            }

            await batch.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
            foreach (DbBatchCommand one in batch.BatchCommands)
            {
                changed += Changed(one.RecordsAffected);
            }

            start += size;
        }

        return changed;
    }

    private async Task<long> LoadPostgres(DbConnection connection, DbTransaction transaction, string table,
        IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, long most, CancellationToken stop)
    {
        const int part = 50_000;
        string names = string.Join(", ", columns.Select(static (_, i) => $"c{i + 1}"));
        string parameters = string.Join(", ", columns.Select((_, i) => session.Driver.Marker(i + 1)));
        string sent = $"insert into {table} ({string.Join(", ", columns)}) select {names} from unnest({parameters}) as v ({names})";
        long changed = 0;
        for (int start = 0; start < rows.Count && changed <= most;)
        {
            stop.ThrowIfCancellationRequested();
            int size = Math.Min(part, rows.Count - start);
            await using DbCommand command = Prepare(connection, transaction, sent);
            for (int c = 0; c < columns.Count; c++)
            {
                object sample = rows.First(row => row[c] is not null)[c]!;
                object values = sample switch
                {
                    long => Pack<long?>(rows, start, size, c),
                    double => Pack<double?>(rows, start, size, c),
                    bool => Pack<bool?>(rows, start, size, c),
                    _ => Pack<string?>(rows, start, size, c),
                };
                command.Parameters.Add(session.Driver.Parameter($"@p{c + 1}", values));
            }

            changed += Changed(await command.ExecuteNonQueryAsync(stop).ConfigureAwait(false));
            start += size;
        }

        return changed;
    }

    private static T[] Pack<T>(IReadOnlyList<object?[]> rows, int start, int size, int column)
    {
        T[] packed = new T[size];
        for (int i = 0; i < size; i++)
        {
            packed[i] = (T)rows[start + i][column]!;
        }

        return packed;
    }

    private async Task<long> LoadServer(DbConnection connection, DbTransaction transaction, string table,
        IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, Type type, PropertyInfo count, CancellationToken stop)
    {
        Type options = type.Assembly.GetType("Microsoft.Data.SqlClient.SqlBulkCopyOptions", throwOnError: true)!;
        object copy = Activator.CreateInstance(type, connection, Enum.Parse(options, "CheckConstraints, FireTriggers, KeepNulls"), transaction)!;
        using IDisposable closing = (IDisposable)copy;
        type.GetProperty("DestinationTableName")!.SetValue(copy, table);
        type.GetProperty("BulkCopyTimeout")!.SetValue(copy, seconds);
        type.GetProperty("EnableStreaming")!.SetValue(copy, true);
        object mappings = type.GetProperty("ColumnMappings")!.GetValue(copy)!;
        MethodInfo add = mappings.GetType().GetMethod("Add", [typeof(int), typeof(string)])!;
        for (int c = 0; c < columns.Count; c++)
        {
            add.Invoke(mappings, [c, columns[c].Trim('[', ']', '"')]);
        }

        await using RowsAsReader reader = new(rows, columns.Count);
        try
        {
            await ((Task)type.GetMethod("WriteToServerAsync", [typeof(DbDataReader), typeof(CancellationToken)])!
                .Invoke(copy, BindingFlags.DoNotWrapExceptions, null, [reader, stop], null)!).ConfigureAwait(false);
            return Changed((long)count.GetValue(copy)!);
        }
        catch (InvalidOperationException) when (connection.State == ConnectionState.Open && !stop.IsCancellationRequested)
        {
            throw DatabaseErrors.Stop("Refused", "The database refused the rows. Check its rules and try again.");
        }
    }

    private sealed class RowsAsReader(IReadOnlyList<object?[]> rows, int columns) : DbDataReader
    {
        private int at = -1;

        public override int FieldCount => columns;

        public override int Depth => 0;

        public override bool HasRows => rows.Count > 0;

        public override bool IsClosed => false;

        public override int RecordsAffected => -1;

        public override object this[int ordinal] => GetValue(ordinal);

        public override object this[string name] => throw new NotSupportedException();

        public override bool Read() => ++at < rows.Count;

        public override object GetValue(int ordinal) => rows[at][ordinal] ?? DBNull.Value;

        public override bool IsDBNull(int ordinal) => rows[at][ordinal] is null;

        public override Type GetFieldType(int ordinal) => rows.First(r => r[ordinal] is not null)[ordinal]!.GetType();

        public override string GetName(int ordinal) => $"c{ordinal + 1}";

        public override int GetOrdinal(string name) => int.Parse(name.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) - 1;

        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;

        public override bool NextResult() => false;

        public override int GetValues(object[] values)
        {
            int count = Math.Min(values.Length, FieldCount);
            for (int i = 0; i < count; i++)
            {
                values[i] = GetValue(i);
            }

            return count;
        }

        public override bool GetBoolean(int ordinal) => (bool)rows[at][ordinal]!;

        public override long GetInt64(int ordinal) => (long)rows[at][ordinal]!;

        public override double GetDouble(int ordinal) => (double)rows[at][ordinal]!;

        public override string GetString(int ordinal) => (string)rows[at][ordinal]!;

        public override byte GetByte(int ordinal) => throw new NotSupportedException();

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override char GetChar(int ordinal) => throw new NotSupportedException();

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();

        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();

        public override float GetFloat(int ordinal) => throw new NotSupportedException();

        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();

        public override short GetInt16(int ordinal) => throw new NotSupportedException();

        public override int GetInt32(int ordinal) => throw new NotSupportedException();

        public override System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();
    }
}
