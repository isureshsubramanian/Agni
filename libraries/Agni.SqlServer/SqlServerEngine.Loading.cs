using System.Data;
using System.Data.Common;
using System.Reflection;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.SqlServer;

public sealed partial class SqlServerEngine
{
    protected override async Task<long?> LoadMany(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, LibraryCommand command, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken)
    {
        if (command.InsertTable is { } table && CanLoad(rows, command.InsertColumns.Count)
            && connection.GetType().Assembly.GetType("Microsoft.Data.SqlClient.SqlBulkCopy") is { } copy
            && copy.GetProperty("RowsCopied64") is { } count
            && !await FillsIdentity(driver, connection, transaction, table, command.InsertColumns, seconds, cancellationToken).ConfigureAwait(false))
        {
            return await LoadServer(driver, connection, transaction, table, command.InsertColumns, rows, copy, count, seconds, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<bool> FillsIdentity(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, string table, IReadOnlyList<string> columns, int seconds, CancellationToken cancellationToken)
    {
        await using DbCommand ask = Prepare(connection, transaction, "select name from sys.identity_columns where object_id = object_id(@p1)", seconds);
        ask.Parameters.Add(driver.Parameter("@p1", table));
        return await ask.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string identity
            && columns.Any(column => column.Trim('[', ']', '"').Equals(identity, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<long> LoadServer(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, string table,
        IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, Type type, PropertyInfo count, int seconds, CancellationToken cancellationToken)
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
                .Invoke(copy, BindingFlags.DoNotWrapExceptions, null, [reader, cancellationToken], null)!).ConfigureAwait(false);
            return Changed((long)count.GetValue(copy)!);
        }
        catch (InvalidOperationException) when (connection.State == ConnectionState.Open && !cancellationToken.IsCancellationRequested)
        {
            throw Stop("Refused", "The database refused the rows. Check its rules and try again.");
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
