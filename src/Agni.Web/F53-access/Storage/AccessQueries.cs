using System.Data.Common;

namespace Agni.Web.Access;

internal static class AccessQueries
{
    internal static async ValueTask<List<T>> ReadAsync<T>(AccessCommand command, DbConnection connection, DbTransaction? transaction,
        string text, Func<DbDataReader, T> read, CancellationToken cancellationToken)
    {
        DbCommand database = command.Build(connection, transaction, text);
        try
        {
            DbDataReader reader = await database.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var rows = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    rows.Add(read(reader));

                return rows;
            }
            finally
            {
                await reader.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await database.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static async ValueTask<int> ChangeAsync(AccessCommand command, DbConnection connection, DbTransaction? transaction,
        string text, CancellationToken cancellationToken)
    {
        DbCommand database = command.Build(connection, transaction, text);
        try
        {
            return await database.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await database.DisposeAsync().ConfigureAwait(false);
        }
    }
}
