using System.Data.Common;
using Agni.Runtime;
using Agni.Sql;
using Agni.Sqlite;
using Agni.Postgres;
using Agni.SqlServer;

namespace Agni.Database.Checks;

internal sealed class RunningDatabase : IAsyncDisposable
{
    private readonly DbConnection _connection;
    private readonly SqlEngine _engine;

    private RunningDatabase(DbConnection connection, SqlEngine engine) => (_connection, _engine) = (connection, engine);

    public static string DriverPackage(DatabaseEngine engine) => EngineFor(engine).DriverPackage;

    private static SqlEngine EngineFor(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => SqliteEngine.Instance,
        DatabaseEngine.Postgres => PostgresEngine.Instance,
        DatabaseEngine.SqlServer => SqlServerEngine.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(engine)),
    };

    public static bool IsConnectionLost(Exception exception) =>
        exception is DbException or IOException or InvalidOperationException or TimeoutException;

    public static async Task<(RunningDatabase? Database, string? Problem)> OpenAsync(DatabaseEngine engine, CancellationToken stop)
    {
        SqlEngine selected = EngineFor(engine);
        (DbConnection? connection, LibraryFailure? failure) = await DatabaseDriver.Connect(
            selected, Environment.GetEnvironmentVariable("DATABASE_URL"), stop).ConfigureAwait(false);
        if (connection is not null && failure is null)
        {
            return (new RunningDatabase(connection, selected), null);
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        return (null, failure is null ? null : $"Agni could not open the database that DATABASE_URL names ({failure.Kind}). {failure.Message}");
    }

    public async Task<(DescribedCommand? Command, string? Problem)> DescribeAsync(string written, SqlUse use, SqlCommandText scalar, CancellationToken stop)
    {
        (DatabaseShape? shape, LibraryFailure? failure) = await DatabaseStructure.DescribeGuarded(
            _connection, _engine, scalar.Sent, use == SqlUse.Change, scalar.Values, alreadyChecked: false, stop).ConfigureAwait(false);
        return shape is null
            ? (null, failure?.Message ?? "Check the SQL command against the database.")
            : (new DescribedCommand(written, use, shape.Values, [.. shape.Columns.Select(static column => new DescribedColumn(column.Name, column.Type, column.MayBeEmpty))]) { Sent = scalar.Sent }, null);
    }

    public async Task<bool> HasChangeRecordAsync(CancellationToken stop)
    {
        await using DbCommand command = _connection.CreateCommand();
        command.CommandText = _engine.Kind switch
        {
            "postgresql" => "select 1 where to_regclass('agni_changes') is not null",
            "sqlserver" => "select 1 where object_id('agni_changes', 'U') is not null",
            _ => "select 1 from sqlite_schema where type = 'table' and name = 'agni_changes' collate nocase",
        };
        return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is not (null or DBNull);
    }

    public async Task<string?> AdviceAsync(CancellationToken stop)
    {
        await using DbCommand command = _connection.CreateCommand();
        switch (_engine.Kind)
        {
            case "sqlserver":
                command.CommandText = "select is_read_committed_snapshot_on from sys.databases where database_id = db_id()";
                return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is false
                    ? "Ask the database owner to switch on READ_COMMITTED_SNAPSHOT so readers do not wait for changes."
                    : null;
            case "sqlite":
                command.CommandText = "pragma journal_mode";
                return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is string mode
                    && !mode.Equals("wal", StringComparison.OrdinalIgnoreCase)
                    ? "Ask the database owner to switch SQLite to write-ahead log mode."
                    : null;
            default:
                return null;
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
