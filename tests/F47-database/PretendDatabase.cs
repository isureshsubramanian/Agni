using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Agni.Tests.DatabaseGroup;

internal sealed class PretendDatabase : DbProviderFactory
{
    internal ConcurrentQueue<string> Events { get; } = new();
    internal ConcurrentQueue<Execution> Commands { get; } = new();
    internal ConcurrentQueue<string> Addresses { get; } = new();
    internal Func<Execution, int> Change { get; set; } = static _ => 1;
    internal Func<Execution, DbDataReader> Read { get; set; } = static _ => Rows(["id"], [1L]);
    internal Func<Execution, CancellationToken, Task<DbDataReader>>? ReadLater { get; set; }
    internal Action Ending { get; set; } = static () => { };
    internal Action Connecting { get; set; } = static () => { };
    internal Exception? OpenError { get; set; }
    internal Exception? SaveError { get; set; }
    internal Action<int> Starting { get; set; } = static _ => { };
    internal object? Handle { get; set; }

    internal sealed record Execution(string Text, object?[] Values, string[] Names, int Timeout, DbTransaction? Transaction);

    public override DbConnection CreateConnection() => new Connection(this);

    public override DbParameter CreateParameter() => new Parameter();

    internal static DbDataReader Rows(string[] names, params object?[][] rows)
    {
        using var table = new DataTable();
        foreach (string name in names)
        {
            table.Columns.Add(name, typeof(object));
        }

        foreach (object?[] row in rows)
        {
            table.Rows.Add(row);
        }

        return table.CreateDataReader();
    }

    private sealed class Connection(PretendDatabase owner) : DbConnection
    {
        private ConnectionState state;

        [AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "test";
        public override string DataSource => "test";
        public override string ServerVersion => "1";
        public override ConnectionState State => state;
        public int DefaultTimeout { get; set; } = 30;
        public object? Handle => owner.Handle;

        public override void Open()
        {
            owner.Addresses.Enqueue(ConnectionString);
            owner.Connecting();
            if (owner.OpenError is { } error)
            {
                throw error;
            }

            state = ConnectionState.Open;
            owner.Events.Enqueue("open");
        }

        public override void Close()
        {
            if (state == ConnectionState.Open)
            {
                owner.Events.Enqueue("close");
                state = ConnectionState.Closed;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Close();
            }

            base.Dispose(disposing);
        }

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            owner.Starting(DefaultTimeout);
            owner.Events.Enqueue("begin");
            return new Transaction(owner, this, isolationLevel);
        }

        protected override DbCommand CreateDbCommand() => new Command(owner, this);
    }

    private sealed class Transaction(PretendDatabase owner, DbConnection connection, IsolationLevel isolation) : DbTransaction
    {
        private readonly WeakReference<DbConnection> pooled = new(connection);

        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => isolation;
        public override bool SupportsSavepoints => true;

        public override void Commit()
        {
            owner.Events.Enqueue("commit");
            if (owner.SaveError is { } error)
            {
                throw error;
            }
        }

        public override void Rollback()
        {
            if (!pooled.TryGetTarget(out _))
            {
                throw new InvalidOperationException("The pool took back the connection of a collected transaction.");
            }

            owner.Ending();
            owner.Events.Enqueue("rollback");
        }
        public override void Save(string savepointName) => owner.Events.Enqueue("save " + savepointName);
        public override void Rollback(string savepointName) => owner.Events.Enqueue("rollback " + savepointName);
        public override void Release(string savepointName) => owner.Events.Enqueue("release " + savepointName);
    }

    private sealed class Command(PretendDatabase owner, DbConnection connection) : DbCommand
    {
        [AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection { get; } = new Parameters();

        public override void Cancel() => owner.Events.Enqueue("cancel");
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new Parameter();
        public override object ExecuteScalar() => throw new NotSupportedException();

        public override int ExecuteNonQuery()
        {
            int changed = owner.Change(Record());
            foreach (DbParameter parameter in Parameters)
            {
                if (parameter.Direction == ParameterDirection.Output)
                {
                    parameter.Value = (long)changed;
                }
            }

            return changed;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => owner.Read(Record());

        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
            owner.ReadLater is { } later ? later(Record(), cancellationToken) : base.ExecuteDbDataReaderAsync(behavior, cancellationToken);

        private Execution Record()
        {
            DbParameter[] values = Parameters.Cast<DbParameter>().ToArray();
            Execution execution = new(CommandText, [.. values.Select(static parameter => parameter.Value)],
                [.. values.Select(static parameter => parameter.ParameterName)], CommandTimeout, DbTransaction);
            owner.Commands.Enqueue(execution);
            return execution;
        }
    }

    private sealed class Parameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        [AllowNull]
        public override string ParameterName { get; set; } = "";
        public override int Size { get; set; }
        [AllowNull]
        public override string SourceColumn { get; set; } = "";
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() => DbType = DbType.Object;
    }

    private sealed class Parameters : DbParameterCollection
    {
        private readonly List<DbParameter> items = [];

        public override int Count => items.Count;
        public override object SyncRoot => ((ICollection)items).SyncRoot;
        public override int Add(object value)
        {
            items.Add((DbParameter)value);
            return items.Count - 1;
        }

        public override void AddRange(Array values) => items.AddRange(values.Cast<DbParameter>());
        public override void Clear() => items.Clear();
        public override bool Contains(object value) => items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => items.GetEnumerator();
        public override int IndexOf(object value) => items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => items[index];
        protected override DbParameter GetParameter(string parameterName) => GetParameter(IndexOf(parameterName));
        protected override void SetParameter(int index, DbParameter value) => items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => SetParameter(IndexOf(parameterName), value);
    }

    internal sealed class Failure(string message, int code) : DbException(message)
    {
        public int SqliteErrorCode { get; } = code;
    }
}
