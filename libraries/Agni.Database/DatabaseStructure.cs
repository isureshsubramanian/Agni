using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Agni.Runtime;

namespace Agni.Database;

public sealed record DatabaseColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DatabaseShape(IReadOnlyList<string> Values, IReadOnlyList<DatabaseColumn> Columns);

public static partial class DatabaseStructure
{
    private const int LiteNeedsNumber = 20;

    public static async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> Describe(
        DbConnection connection, string engine, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentOutOfRangeException.ThrowIfNegative(values);

        if (Tokens(sent, engine).Any(static token => token.Value is ";" or "--" or "/\u002A")
            || (engine == "sqlite" && !IsSqliteCommand(sent, isChange)))
        {
            return (null, new LibraryFailure("NotAllowed", "Write one select, insert, update or delete command."));
        }

        try
        {
            switch (engine)
            {
                case "postgresql":
                    return (await Postgres(connection, sent, isChange, cancellationToken).ConfigureAwait(false), null);
                case "sqlserver":
                    return await Server(connection, sent, isChange, values, alreadyChecked, cancellationToken).ConfigureAwait(false);
                case "sqlite":
                    return (await Lite(connection, sent, isChange, values, cancellationToken).ConfigureAwait(false), null);
                default:
                    throw new ArgumentOutOfRangeException(nameof(engine));
            }
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or NotSupportedException or XmlException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, engine == "sqlserver" && DatabaseErrors.Code(exception, "Number") == 262
                ? new LibraryFailure("NotAllowed", "The account in DATABASE_URL may not look at command plans, and Agni needs them to check commands. Ask a person to run 'grant showplan to' with the name of this account in the database. A program that only runs does not need this.")
                : new LibraryFailure("StructureChanged", $"The database does not accept this command. Check the names of its tables and columns, and what this account may use.{DatabaseErrors.CodeOf(exception)}"));
        }
    }

    public static async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> DescribeGuarded(
        DbConnection connection, string engine, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken, int seconds = 30)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        clock.CancelAfter(TimeSpan.FromSeconds(seconds));
        using CancellationTokenRegistration interrupt = DatabaseDriver.For(engine).Interrupt(connection, seconds, clock.Token);
        try
        {
            return await Describe(connection, engine, sent, isChange, values, alreadyChecked, clock.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (clock.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return (null, new LibraryFailure("TimeLimit",
                $"Agni could not check this command within {seconds} seconds. Simplify the command, or check it by hand."));
        }
    }

    private static async Task<DatabaseShape> Postgres(DbConnection connection, string sent, bool isChange, CancellationToken stop)
    {
        List<string> values = [];
        await using (DbCommand prepare = connection.CreateCommand())
        {
            prepare.CommandText = $"prepare agni_check as {sent}";
            await prepare.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
        }

        try
        {
            await using DbCommand types = connection.CreateCommand();
            types.CommandText = "select unnest(parameter_types)::text from pg_prepared_statements where name = 'agni_check'";
            await using DbDataReader reader = await types.ExecuteReaderAsync(stop).ConfigureAwait(false);
            while (await reader.ReadAsync(stop).ConfigureAwait(false))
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
        if (!isChange || TopLevelWord(sent, "postgresql", "returning") is not null)
        {
            await using DbCommand look = connection.CreateCommand();
            look.CommandText = sent;
            foreach (string _ in values)
            {
                look.Parameters.Add(Parameter(look, "", null));
            }

            await using DbDataReader reader = await look.ExecuteReaderAsync(CommandBehavior.SchemaOnly | CommandBehavior.KeyInfo, stop).ConfigureAwait(false);
            foreach (DbColumn column in await reader.GetColumnSchemaAsync(stop).ConfigureAwait(false))
            {
                columns.Add(new DatabaseColumn(column.ColumnName, column.DataTypeName ?? "unknown", column.AllowDBNull ?? column.BaseTableName is not null));
            }
        }

        return new DatabaseShape(values, columns);
    }

    private static async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> Server(
        DbConnection connection, string sent, bool isChange, int count, bool alreadyChecked, CancellationToken stop)
    {
        string[] values = [.. Enumerable.Repeat("unknown", count)];
        if (count > 0)
        {
            await using DbCommand ask = connection.CreateCommand();
            ask.CommandText = "sp_describe_undeclared_parameters";
            ask.CommandType = CommandType.StoredProcedure;
            ask.Parameters.Add(LongText(ask, "@tsql", sent));
            await using DbDataReader reader = await ask.ExecuteReaderAsync(stop).ConfigureAwait(false);
            while (await reader.ReadAsync(stop).ConfigureAwait(false))
            {
                if (reader["name"] is string name && name.StartsWith("@p", StringComparison.Ordinal)
                    && int.TryParse(name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    && number >= 1 && number <= count && reader["suggested_system_type_name"] is string type && SqlServerType().IsMatch(type))
                {
                    values[number - 1] = type;
                }
                else
                {
                    throw new InvalidOperationException();
                }
            }
        }

        string declared = string.Join(", ", values.Select(static (type, i) => $"@p{i + 1} {(type == "unknown" ? "bigint" : type)}"));
        if (!alreadyChecked && !await OnlyOneStatement(connection, sent, declared, isChange, stop).ConfigureAwait(false))
        {
            return (null, new LibraryFailure("NotAllowed", "Write one select, insert, update or delete command."));
        }

        List<DatabaseColumn> columns = [];
        await using (DbCommand ask = connection.CreateCommand())
        {
            ask.CommandText = "sp_describe_first_result_set";
            ask.CommandType = CommandType.StoredProcedure;
            ask.Parameters.Add(LongText(ask, "@tsql", sent));
            ask.Parameters.Add(LongText(ask, "@params", declared.Length == 0 ? null : declared));
            await using DbDataReader reader = await ask.ExecuteReaderAsync(stop).ConfigureAwait(false);
            while (await reader.ReadAsync(stop).ConfigureAwait(false))
            {
                columns.Add(new DatabaseColumn(reader["name"] as string ?? "", reader["system_type_name"] as string ?? "unknown", reader["is_nullable"] is not false));
            }
        }

        return (new DatabaseShape(values, columns), null);
    }

    private static async Task<bool> OnlyOneStatement(DbConnection connection, string sent, string declared, bool isChange, CancellationToken stop)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "set showplan_xml on";
        await command.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
        try
        {
            command.CommandText = declared.Length == 0 ? sent : $"declare {declared};\n{sent}";
            await using DbDataReader reader = await command.ExecuteReaderAsync(stop).ConfigureAwait(false);
            List<string> kinds = [];
            do
            {
                while (await reader.ReadAsync(stop).ConfigureAwait(false))
                {
                    XDocument plan = XDocument.Parse(reader.GetString(0));
                    kinds.AddRange(plan.Descendants().Attributes("StatementType").Select(static attribute => attribute.Value));
                }
            }
            while (await reader.NextResultAsync(stop).ConfigureAwait(false));

            return isChange ? kinds is ["INSERT" or "UPDATE" or "DELETE"] : kinds is ["SELECT" or "SELECT WITHOUT QUERY"];
        }
        finally
        {
            command.CommandText = "set showplan_xml off";
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<DatabaseShape> Lite(DbConnection connection, string sent, bool isChange, int values, CancellationToken stop)
    {
        await using DbCommand look = connection.CreateCommand();
        for (int i = 1; i <= values; i++)
        {
            look.Parameters.Add(Parameter(look, $"@p{i}", null));
        }

        look.CommandText = $"explain {sent}";
        await look.ExecuteScalarAsync(stop).ConfigureAwait(false);
        List<DatabaseColumn> columns = [];
        Match? returning = isChange ? TopLevelWord(sent, "sqlite", "returning") : null;
        if (!isChange || returning is not null)
        {
            look.CommandText = returning is null ? sent : LiteReturningSelect(sent, returning);
            IReadOnlyList<DbColumn> found;
            try
            {
                found = await LiteColumns(look, stop).ConfigureAwait(false);
            }
            catch (DbException exception) when (values > 0 && DatabaseErrors.Code(exception, "SqliteErrorCode") == LiteNeedsNumber)
            {
                HashSet<string> numbers = LiteLimitValues(look.CommandText);
                foreach (DbParameter value in look.Parameters)
                {
                    value.Value = numbers.Contains(value.ParameterName) ? 1L : DBNull.Value;
                }

                found = await LiteColumns(look, stop).ConfigureAwait(false);
            }

            foreach (DbColumn column in found)
            {
                bool real = !string.IsNullOrEmpty(column.BaseColumnName) && !string.IsNullOrEmpty(column.BaseTableName);
                columns.Add(new DatabaseColumn(column.ColumnName, real ? column.DataTypeName ?? "" : "",
                    real && await LiteMayBeEmpty(connection, column, stop).ConfigureAwait(false)));
            }
        }

        return new DatabaseShape([.. Enumerable.Repeat("unknown", values)], columns);
    }

    private static async Task<IReadOnlyList<DbColumn>> LiteColumns(DbCommand look, CancellationToken stop)
    {
        await using DbDataReader reader = await look.ExecuteReaderAsync(CommandBehavior.SchemaOnly, stop).ConfigureAwait(false);
        return await reader.GetColumnSchemaAsync(stop).ConfigureAwait(false);
    }

    private static HashSet<string> LiteLimitValues(string sql)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        int depth = 0;
        int? limit = null;
        foreach (Match token in Tokens(sql, "sqlite"))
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

    private static bool IsSqliteCommand(string sent, bool isChange)
    {
        string? verb = TopLevelWord(sent, "sqlite", "select", "insert", "update", "delete")?.Value.ToLowerInvariant();
        return isChange ? verb is "insert" or "update" or "delete" : verb == "select";
    }

    private static string LiteReturningSelect(string sent, Match returning)
    {
        Match change = TopLevelWord(sent, "sqlite", "insert", "update", "delete") ?? throw new InvalidOperationException();
        Match target = SqliteTarget().Match(sent, change.Index);
        if (!target.Success)
        {
            throw new InvalidOperationException();
        }

        string table = target.Groups["table"].Value;
        return $"{sent[..change.Index]}select {sent[(returning.Index + returning.Length)..].TrimStart()} from {table}";
    }

    private static async Task<bool> LiteMayBeEmpty(DbConnection connection, DbColumn column, CancellationToken stop)
    {
        await using DbCommand ask = connection.CreateCommand();
        ask.CommandText = "select \"notnull\" = 1 or (pk = 1 and lower(type) = 'integer' and (select count(*) from pragma_table_info(@p1) where pk > 0) = 1) from pragma_table_info(@p1) where lower(name) = lower(@p2)";
        ask.Parameters.Add(Parameter(ask, "@p1", column.BaseTableName));
        ask.Parameters.Add(Parameter(ask, "@p2", column.BaseColumnName));
        return await ask.ExecuteScalarAsync(stop).ConfigureAwait(false) is not 1L;
    }

    private static Match? TopLevelWord(string sql, string engine, params string[] words)
    {
        int depth = 0;
        foreach (Match token in Tokens(sql, engine))
        {
            switch (token.Value)
            {
                case "(":
                    depth++;
                    break;
                case ")":
                    depth--;
                    break;
                default:
                    if (depth == 0 && words.Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                    {
                        return token;
                    }

                    break;
            }
        }

        return null;
    }

    private static MatchCollection Tokens(string sql, string engine) =>
        (engine == "postgresql" ? PostgresToken() : SqlToken()).Matches(sql);

    private static DbParameter Parameter(DbCommand command, string name, string? value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = (object?)value ?? DBNull.Value;
        return parameter;
    }

    private static DbParameter LongText(DbCommand command, string name, string? value)
    {
        DbParameter parameter = Parameter(command, name, value);
        parameter.DbType = DbType.String;
        parameter.Size = -1;
        return parameter;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]*(?: [A-Za-z][A-Za-z0-9_]*)*(?:\((?:[0-9]+(?:,\s*[0-9]+)?|max)\))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerType();

    private const string Identifier = """(?:"(?:[^"]|"")*"|`(?:[^`]|``)*`|\[(?:[^\]]|\]\])*\]|[\p{L}\p{Nl}_][\w$]*)""";

    [GeneratedRegex("""'(?:[^']|'')*'|""" + Identifier + @"|--|/\*|[();]", RegexOptions.CultureInvariant)]
    private static partial Regex SqlToken();

    [GeneratedRegex("""'(?:[^']|'')*'|"(?:[^"]|"")*"|[\p{L}\p{Nl}_][\w$]*|--|/\*|[();]""", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresToken();

    [GeneratedRegex(@"\G(?:insert\s+into|update|delete\s+from)\s+(?<table>" + Identifier + @"(?:\s*\.\s*" + Identifier + @")?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqliteTarget();
}
