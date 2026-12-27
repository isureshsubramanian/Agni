using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.SqlServer;

public sealed partial class SqlServerEngine
{
    private const string Package = "Microsoft.Data.SqlClient";
    private const string FactoryType = Package + ".SqlClientFactory";
    private const string ExceptionType = Package + ".SqlException";
    private const string BulkCopyType = Package + ".SqlBulkCopy";
    private const string OptionsType = Package + ".SqlBulkCopyOptions";
    private const string ConnectionType = Package + ".SqlConnection";
    private const string TransactionType = Package + ".SqlTransaction";
    private const string MappingType = Package + ".SqlBulkCopyColumnMappingCollection";
    private const string InstanceField = "Instance";
    private const string NumberGetter = "get_Number";
    private const string CopyConstructor = ".ctor";
    private const string CheckConstraints = "CheckConstraints";
    private const string FireTriggers = "FireTriggers";
    private const string KeepNulls = "KeepNulls";
    private const string CountGetter = "get_RowsCopied64";
    private const string DestinationSetter = "set_DestinationTableName";
    private const string TimeoutSetter = "set_BulkCopyTimeout";
    private const string StreamingSetter = "set_EnableStreaming";
    private const string MappingsGetter = "get_ColumnMappings";
    private const string AddMapping = "Add";
    private const string WriteRows = "WriteToServerAsync";

    private static readonly Lazy<DriverMembers> Driver = new(() => Instance.BindDriver());

    [DynamicDependency(InstanceField, FactoryType, Package)]
    [DynamicDependency(NumberGetter + "()", ExceptionType, Package)]
    [DynamicDependency("#ctor(" + ConnectionType + "," + OptionsType + "," + TransactionType + ")", BulkCopyType, Package)]
    [DynamicDependency(CheckConstraints, OptionsType, Package)]
    [DynamicDependency(FireTriggers, OptionsType, Package)]
    [DynamicDependency(KeepNulls, OptionsType, Package)]
    [DynamicDependency(CountGetter + "()", BulkCopyType, Package)]
    [DynamicDependency(DestinationSetter + "(System.String)", BulkCopyType, Package)]
    [DynamicDependency(TimeoutSetter + "(System.Int32)", BulkCopyType, Package)]
    [DynamicDependency(StreamingSetter + "(System.Boolean)", BulkCopyType, Package)]
    [DynamicDependency(MappingsGetter + "()", BulkCopyType, Package)]
    [DynamicDependency(AddMapping + "(System.Int32,System.String)", MappingType, Package)]
    [DynamicDependency(WriteRows + "(System.Data.Common.DbDataReader,System.Threading.CancellationToken)", BulkCopyType, Package)]
    private DriverMembers BindDriver()
    {
        Type? factoryType = Type.GetType(FactoryType + ", " + Package);
        if (factoryType is null && LoadDriverFromOutput(typeof(SqlServerEngine).Assembly, Package))
        {
            factoryType = Type.GetType(FactoryType + ", " + Package);
        }

        var factory = factoryType?.GetField(InstanceField, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as DbProviderFactory
            ?? throw MissingDriver(FactoryType + "." + InstanceField);
        MethodInfo number = Type.GetType(ExceptionType + ", " + Package)
            ?.GetMethod(NumberGetter, Type.EmptyTypes) ?? throw MissingDriver(NumberGetter);
        Type connection = Type.GetType(ConnectionType + ", " + Package) ?? throw MissingDriver(ConnectionType);
        Type transaction = Type.GetType(TransactionType + ", " + Package) ?? throw MissingDriver(TransactionType);
        Type options = Type.GetType(OptionsType + ", " + Package) ?? throw MissingDriver(OptionsType);
        if (!Enum.TryParse(options, CheckConstraints + ", " + FireTriggers + ", " + KeepNulls, out object? flags))
        {
            throw MissingDriver(OptionsType);
        }

        Type copy = Type.GetType(BulkCopyType + ", " + Package) ?? throw MissingDriver(BulkCopyType);
        ConstructorInfo constructor = copy.GetConstructor([connection, options, transaction])
            ?? throw MissingDriver(BulkCopyType + "." + CopyConstructor);
        MethodInfo count = copy.GetMethod(CountGetter, Type.EmptyTypes) ?? throw MissingDriver(CountGetter);
        MethodInfo destination = copy.GetMethod(DestinationSetter, [typeof(string)]) ?? throw MissingDriver(DestinationSetter);
        MethodInfo timeout = copy.GetMethod(TimeoutSetter, [typeof(int)]) ?? throw MissingDriver(TimeoutSetter);
        MethodInfo streaming = copy.GetMethod(StreamingSetter, [typeof(bool)]) ?? throw MissingDriver(StreamingSetter);
        MethodInfo mappings = copy.GetMethod(MappingsGetter, Type.EmptyTypes) ?? throw MissingDriver(MappingsGetter);
        MethodInfo add = Type.GetType(MappingType + ", " + Package)
            ?.GetMethod(AddMapping, [typeof(int), typeof(string)]) ?? throw MissingDriver(AddMapping);
        MethodInfo write = copy.GetMethod(WriteRows, [typeof(DbDataReader), typeof(CancellationToken)]) ?? throw MissingDriver(WriteRows);
        return new(factory, number, constructor, flags, count, destination, timeout, streaming, mappings, add, write);
    }

    private sealed record DriverMembers(DbProviderFactory Factory, MethodInfo Number, ConstructorInfo Copy, object Options,
        MethodInfo Count, MethodInfo Destination, MethodInfo Timeout, MethodInfo Streaming, MethodInfo Mappings,
        MethodInfo AddMapping, MethodInfo Write);

    protected override async Task<long?> LoadMany(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, LibraryCommand command, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken)
    {
        if (command.InsertTable is { } table && CanLoad(rows, command.InsertColumns.Count)
            && IsPackageType(connection)
            && !await FillsIdentity(driver, connection, transaction, table, command.InsertColumns, seconds, cancellationToken).ConfigureAwait(false))
        {
            return await LoadServer(driver, connection, transaction, table, command.InsertColumns, rows, Driver.Value, seconds, cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, DriverMembers members, int seconds, CancellationToken cancellationToken)
    {
        object copy = members.Copy.Invoke([connection, members.Options, transaction]);
        using IDisposable closing = (IDisposable)copy;
        members.Destination.Invoke(copy, [table]);
        members.Timeout.Invoke(copy, [seconds]);
        members.Streaming.Invoke(copy, [true]);
        object mappings = members.Mappings.Invoke(copy, null)!;
        for (int c = 0; c < columns.Count; c++)
        {
            members.AddMapping.Invoke(mappings, [c, columns[c].Trim('[', ']', '"')]);
        }

        await using RowsAsReader reader = new(rows, columns.Count);
        try
        {
            await ((Task)members.Write.Invoke(copy, BindingFlags.DoNotWrapExceptions, null, [reader, cancellationToken], null)!).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return Changed((long)members.Count.Invoke(copy, null)!);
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

        [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        public override Type GetFieldType(int ordinal) => rows.First(r => r[ordinal] is not null)[ordinal] switch
        {
            long => typeof(long),
            double => typeof(double),
            bool => typeof(bool),
            string => typeof(string),
            _ => throw new NotSupportedException(),
        };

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
