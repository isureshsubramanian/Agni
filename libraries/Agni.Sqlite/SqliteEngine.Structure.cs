using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Agni.Runtime;
using Agni.Sql;

namespace Agni.Sqlite;

public sealed partial class SqliteEngine
{
    protected override async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> ReadShape(DbConnection connection, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken) =>
        (await Lite(connection, sent, isChange, values, cancellationToken).ConfigureAwait(false), null);

    private async Task<DatabaseShape> Lite(DbConnection connection, string sent, bool isChange, int values, CancellationToken cancellationToken)
    {
        await using DbCommand look = connection.CreateCommand();
        for (int i = 1; i <= values; i++)
        {
            look.Parameters.Add(DescribeParameter(look, $"@p{i}", null));
        }

        look.CommandText = $"explain {sent}";
        await look.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        List<DatabaseColumn> columns = [];
        Match? returning = isChange ? TopLevelWord(sent, "returning") : null;
        if (!isChange || returning is not null)
        {
            look.CommandText = returning is null ? sent : LiteReturningSelect(sent, returning);
            IReadOnlyList<DbColumn> found;
            try
            {
                found = await LiteColumns(look, cancellationToken).ConfigureAwait(false);
            }
            catch (DbException exception) when (values > 0 && ErrorNumber(exception, "SqliteErrorCode") == LiteNeedsNumber)
            {
                HashSet<string> numbers = LiteLimitValues(look.CommandText);
                foreach (DbParameter value in look.Parameters)
                {
                    value.Value = numbers.Contains(value.ParameterName) ? 1L : DBNull.Value;
                }

                found = await LiteColumns(look, cancellationToken).ConfigureAwait(false);
            }

            foreach (DbColumn column in found)
            {
                bool real = !string.IsNullOrEmpty(column.BaseColumnName) && !string.IsNullOrEmpty(column.BaseTableName);
                columns.Add(new DatabaseColumn(column.ColumnName, real ? column.DataTypeName ?? "" : "",
                    real && await LiteMayBeEmpty(connection, column, cancellationToken).ConfigureAwait(false)));
            }
        }

        return new DatabaseShape([.. Enumerable.Repeat("unknown", values)], columns);
    }

    private static async Task<IReadOnlyList<DbColumn>> LiteColumns(DbCommand look, CancellationToken cancellationToken)
    {
        await using DbDataReader reader = await look.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken).ConfigureAwait(false);
        return await reader.GetColumnSchemaAsync(cancellationToken).ConfigureAwait(false);
    }

    private HashSet<string> LiteLimitValues(string sql)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        int depth = 0;
        int? limit = null;
        foreach (Match token in Tokens(sql))
        {
            if (token.Value == "(")
            {
                depth++;
            }
            else if (token.Value == ")")
            {
                depth--;
                limit = depth < limit ? null : limit;
            }
            else if (token.Value.Equals("limit", StringComparison.OrdinalIgnoreCase))
            {
                limit ??= depth;
            }
            else if (limit is not null && token.Index > 0 && sql[token.Index - 1] == '@')
            {
                names.Add($"@{token.Value}");
            }
        }

        return names;
    }

    protected override bool AllowsCommand(string sent, bool isChange)
    {
        string? verb = TopLevelWord(sent, "select", "insert", "update", "delete")?.Value.ToLowerInvariant();
        return isChange ? verb is "insert" or "update" or "delete" : verb == "select";
    }

    private string LiteReturningSelect(string sent, Match returning)
    {
        Match change = TopLevelWord(sent, "insert", "update", "delete") ?? throw new InvalidOperationException();
        Match target = SqliteTarget().Match(sent, change.Index);
        if (!target.Success)
        {
            throw new InvalidOperationException();
        }

        string table = target.Groups["table"].Value;
        return $"{sent[..change.Index]}select {sent[(returning.Index + returning.Length)..].TrimStart()} from {table}";
    }

    private static async Task<bool> LiteMayBeEmpty(DbConnection connection, DbColumn column, CancellationToken cancellationToken)
    {
        await using DbCommand ask = connection.CreateCommand();
        ask.CommandText = "select \"notnull\" = 1 or (pk = 1 and lower(type) = 'integer' and (select count(*) from pragma_table_info(@p1) where pk > 0) = 1) from pragma_table_info(@p1) where lower(name) = lower(@p2)";
        ask.Parameters.Add(DescribeParameter(ask, "@p1", column.BaseTableName));
        ask.Parameters.Add(DescribeParameter(ask, "@p2", column.BaseColumnName));
        return await ask.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1L;
    }

    private const int LiteNeedsNumber = 20;

    [GeneratedRegex(@"\G(?:insert\s+into|update|delete\s+from)\s+(?<table>" + Identifier + @"(?:\s*\.\s*" + Identifier + @")?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqliteTarget();
}
