using System.Data;
using System.Data.Common;
using System.Globalization;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public delegate Task<DbConnection> OpenDataConnectionAsync(long? actor, CancellationToken cancellationToken);

internal static class DatabaseCommands
{
    internal static bool Covers(CommandCatalog catalog, IReadOnlyDictionary<string, string> expected)
    {
        if (catalog.Provider == RowProvider.Sqlite)
        {
            return expected.Count == 0;
        }

        HashSet<string> tables = catalog.Operations.Values.Select(static op => op.Table).ToHashSet(StringComparer.Ordinal);
        return tables.SetEquals(expected.Keys) && expected.Values.All(static name => !string.IsNullOrWhiteSpace(name));
    }

    internal static DbCommand Prepare(DbConnection connection, DbTransaction? transaction, RowProvider provider,
        string statement, IReadOnlyList<object> values)
    {
        DbCommand command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            command.CommandText = statement;
            for (int i = 0; i < values.Count; i++)
            {
                DbParameter parameter = command.CreateParameter();
                if (provider != RowProvider.Postgres)
                {
                    parameter.ParameterName = "@p" + (i + 1).ToString(CultureInfo.InvariantCulture);
                }

                parameter.DbType = values[i] switch
                {
                    byte[] => DbType.Binary,
                    long => DbType.Int64,
                    string => DbType.String,
                    bool => DbType.Boolean,
                    _ => throw new InvalidDataException("Unexpected parameter type."),
                };
                parameter.Value = values[i];
                command.Parameters.Add(parameter);
            }

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    internal static async Task<bool> HasRuleAsync(DbConnection connection, DbTransaction? transaction, RowProvider provider,
        string table, string? expectedRule, Effect effect, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (provider == RowProvider.Sqlite)
        {
            return expectedRule is null;
        }

        if (string.IsNullOrWhiteSpace(expectedRule) || !SiteCheck.IsFieldName(table))
        {
            return false;
        }

        const string postgres = """
            select 1 from pg_catalog.pg_policy as p
            where p.polrelid = pg_catalog.to_regclass(pg_catalog.quote_ident($1))
              and pg_catalog.row_security_active(p.polrelid) and p.polname = $2
              and p.polcmd in ('*', cast($3 as "char"))
              and (p.polqual is not null or (p.polcmd = 'a' and p.polwithcheck is not null))
              and (0 = any(p.polroles) or exists
                (select 1 from pg_catalog.unnest(p.polroles) as role_id
                 where pg_catalog.pg_has_role(role_id, 'usage')))
            """;
        const string sqlServer = """
            select top (1) 1 from sys.security_policies as p
            join sys.security_predicates as f on f.object_id = p.object_id
            where p.is_enabled = 1 and f.target_object_id = object_id(@p1, N'U')
              and p.name = @p2 and ((@p3 = 'a' and f.predicate_type = 1 and f.operation_desc = 'AFTER INSERT')
                or (@p3 <> 'a' and f.predicate_type = 0))
            """;
        string sql = provider switch
        {
            RowProvider.Postgres => postgres,
            RowProvider.SqlServer => sqlServer,
            _ => throw new InvalidDataException("Unsupported database."),
        };
        string operation = effect switch
        {
            _ when effect.IsRead => "r",
            Create => "a",
            ChangeOne => "w",
            RemoveOne => "d",
            _ => throw new InvalidDataException("Unsupported database action."),
        };
        object[] values = [table, expectedRule, operation];
        await using DbCommand check = Prepare(connection, transaction, provider, sql, values);
        return await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }
}
