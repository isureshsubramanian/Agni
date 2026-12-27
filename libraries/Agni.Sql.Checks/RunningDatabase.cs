using System.Data.Common;
using Agni.Runtime;

namespace Agni.Sql.Checks;

internal sealed class RunningDatabase : IAsyncDisposable
{
    private readonly DbConnection _connection;
    private readonly SqlRules _rules;

    private RunningDatabase(DbConnection connection, SqlRules rules) => (_connection, _rules) = (connection, rules);

    public static bool IsConnectionLost(Exception exception) =>
        exception is DbException or IOException or InvalidOperationException or TimeoutException;

    public static async Task<(RunningDatabase? Database, string? Problem)> OpenAsync(SqlRules rules, CancellationToken stop)
    {
        (DbConnection? connection, LibraryFailure? failure) = await rules.ConnectAsync(stop).ConfigureAwait(false);
        if (connection is not null && failure is null)
        {
            return (new RunningDatabase(connection, rules), null);
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        return (null, failure is null ? null : $"Agni could not open the database that DATABASE_URL names ({failure.Kind}). {failure.Message}");
    }

    public async Task<(DescribedCommand? Command, string? Problem)> DescribeAsync(string written, SqlUse use, SqlCommandText scalar, CancellationToken stop)
    {
        var (shape, failure) = await _rules.DescribeAsync(_connection, scalar, use, stop).ConfigureAwait(false);
        return shape is null
            ? (null, failure?.Message ?? "Check the SQL command against the database.")
            : (new DescribedCommand(written, use, shape.Values, [.. shape.Columns.Select(static column => new DescribedColumn(column.Name, column.Type, column.MayBeEmpty))]) { Sent = scalar.Sent }, null);
    }

    public async Task<bool> HasChangeRecordAsync(CancellationToken stop)
    {
        await using DbCommand command = _connection.CreateCommand();
        command.CommandText = _rules.ChangeRecordQuery;
        return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is not (null or DBNull);
    }

    public async Task<string?> AdviceAsync(CancellationToken stop)
    {
        if (_rules.AdviceQuery is not { } query)
        {
            return null;
        }

        await using DbCommand command = _connection.CreateCommand();
        command.CommandText = query;
        return _rules.Advice(await command.ExecuteScalarAsync(stop).ConfigureAwait(false));
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
