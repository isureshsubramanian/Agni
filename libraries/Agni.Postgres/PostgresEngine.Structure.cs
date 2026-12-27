using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.Postgres;

public sealed partial class PostgresEngine
{
    protected override async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> ReadShape(DbConnection connection, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken) =>
        (await Postgres(connection, sent, isChange, cancellationToken).ConfigureAwait(false), null);

    private async Task<DatabaseShape> Postgres(DbConnection connection, string sent, bool isChange, CancellationToken cancellationToken)
    {
        List<string> values = [];
        await using (DbCommand prepare = connection.CreateCommand())
        {
            prepare.CommandText = $"prepare agni_check as {sent}";
            await prepare.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using DbCommand types = connection.CreateCommand();
            types.CommandText = "select unnest(parameter_types)::text from pg_prepared_statements where name = 'agni_check'";
            await using DbDataReader reader = await types.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                values.Add(reader.GetString(0));
            }
        }
        finally
        {
            await using DbCommand forget = connection.CreateCommand();
            forget.CommandText = "deallocate agni_check";
            await forget.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }

        List<DatabaseColumn> columns = [];
        if (!isChange || TopLevelWord(sent, "returning") is not null)
        {
            await using DbCommand look = connection.CreateCommand();
            look.CommandText = sent;
            foreach (string _ in values)
            {
                look.Parameters.Add(DescribeParameter(look, "", null));
            }

            await using DbDataReader reader = await look.ExecuteReaderAsync(CommandBehavior.SchemaOnly | CommandBehavior.KeyInfo, cancellationToken).ConfigureAwait(false);
            foreach (DbColumn column in await reader.GetColumnSchemaAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(new DatabaseColumn(column.ColumnName, column.DataTypeName ?? "unknown", column.AllowDBNull ?? column.BaseTableName is not null));
            }
        }

        return new DatabaseShape(values, columns);
    }

    protected override Regex TokenPattern => PostgresToken();

    [GeneratedRegex("""'(?:[^']|'')*'|"(?:[^"]|"")*"|[\p{L}\p{Nl}_][\w$]*|--|/\*|[();]""", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresToken();
}
