using System.Data.Common;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.Postgres;

public sealed partial class PostgresEngine
{
    protected override async Task<long?> LoadMany(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, LibraryCommand command, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken)
    {
        if (command.InsertTable is { } table && CanLoad(rows, command.InsertColumns.Count))
        {
            return await LoadPostgres(driver, connection, transaction, table, command.InsertColumns, rows, most, seconds, cancellationToken).ConfigureAwait(false);
        }

        return connection.CanCreateBatch
            ? await ManyBatched(driver, connection, transaction, command.Sent, rows, most, seconds, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private static async Task<long> ManyBatched(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, string sent,
        IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken)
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
                AddValues(driver, one.Parameters, rows[i]);
                batch.BatchCommands.Add(one);
            }

            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            foreach (DbBatchCommand one in batch.BatchCommands)
            {
                changed += Changed(one.RecordsAffected);
            }

            start += size;
        }

        return changed;
    }

    private async Task<long> LoadPostgres(DatabaseDriver driver, DbConnection connection, DbTransaction transaction, string table,
        IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken)
    {
        const int part = 50_000;
        string names = string.Join(", ", columns.Select(static (_, i) => $"c{i + 1}"));
        string parameters = string.Join(", ", columns.Select((_, i) => ParameterMarker(i + 1)));
        string sent = $"insert into {table} ({string.Join(", ", columns)}) select {names} from unnest({parameters}) as v ({names})";
        long changed = 0;
        for (int start = 0; start < rows.Count && changed <= most;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int size = Math.Min(part, rows.Count - start);
            await using DbCommand command = Prepare(connection, transaction, sent, seconds);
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
                command.Parameters.Add(driver.Parameter($"@p{c + 1}", values));
            }

            changed += Changed(await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false));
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
}
