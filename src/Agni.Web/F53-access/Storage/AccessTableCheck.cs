using System.Data.Common;

namespace Agni.Web.Access;

internal static class AccessTableCheck
{
    internal static async Task RunAsync(AccessDialect dialect, DbConnection connection, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        Dictionary<string, HashSet<string>> found = await ColumnsAsync(dialect, connection, cancellationToken).ConfigureAwait(false);
        foreach (AccessTable table in AccessTables.Tables)
        {
            if (!found.TryGetValue(table.Name, out HashSet<string>? columns))
            {
                problems.Add("missing table " + table.Name);
                continue;
            }

            problems.AddRange(table.Columns.Where(column => !columns.Contains(column)).Select(column => $"missing column {table.Name}.{column}"));
        }

        if (problems.Count == 0)
        {
            long version = await VersionAsync(dialect, connection, cancellationToken).ConfigureAwait(false);
            if (version < AccessTables.Version)
                problems.Add($"the tables are at version {version}, and this program needs version {AccessTables.Version}");
        }

        if (problems.Count == 0 && dialect.Database == AccessDatabase.Sqlite &&
            !await ForeignKeysOnAsync(dialect, connection, cancellationToken).ConfigureAwait(false))
        {
            throw new AccessStorageException(
                "The SQLite connection does not check foreign keys. Add \"Foreign Keys=True\" to the connection text, or connect with an sqlite: address.");
        }

        if (problems.Count > 0)
        {
            throw new AccessStorageException(
                $"The login tables in the {AccessTables.Name(dialect.Database)} database are not ready: {string.Join("; ", problems)}. " +
                $"Print the script with `{AccessTables.PrintCommand}` and run it once as the owner of the database. " +
                "If the tables are there, give the program's account the rights named at the top of the script. " +
                "The program never creates or changes tables itself.");
        }
    }

    private static async Task<Dictionary<string, HashSet<string>>> ColumnsAsync(AccessDialect dialect, DbConnection connection,
        CancellationToken cancellationToken)
    {
        var command = new AccessCommand(dialect);
        string text = dialect.Database switch
        {
            AccessDatabase.PostgreSql =>
                "SELECT c.table_name, c.column_name FROM information_schema.columns c " +
                $"WHERE c.table_schema = current_schema() AND c.table_name LIKE {command.Text("agni%")}",
            AccessDatabase.SqlServer =>
                "SELECT c.TABLE_NAME, c.COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS c " +
                $"WHERE c.TABLE_SCHEMA = SCHEMA_NAME() AND c.TABLE_NAME LIKE {command.Text("agni%")}",
            _ =>
                "SELECT m.name, p.name FROM sqlite_master m JOIN pragma_table_info(m.name) p " +
                $"WHERE m.type = {command.Text("table")} AND m.name LIKE {command.Text("agni%")}"
        };
        var found = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, column) in await ReadAsync(command, connection, text,
            reader => (AccessColumns.Text(reader, 0), AccessColumns.Text(reader, 1)), cancellationToken).ConfigureAwait(false))
        {
            if (!found.TryGetValue(table, out HashSet<string>? columns))
                found[table] = columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            columns.Add(column);
        }

        return found;
    }

    private static async Task<long> VersionAsync(AccessDialect dialect, DbConnection connection, CancellationToken cancellationToken)
    {
        var command = new AccessCommand(dialect);
        List<long> versions = await ReadAsync(command, connection, "SELECT v.version FROM agni_schema_version v",
            reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return versions.Count == 0 ? 0 : versions.Max();
    }

    private static async Task<bool> ForeignKeysOnAsync(AccessDialect dialect, DbConnection connection, CancellationToken cancellationToken)
    {
        var command = new AccessCommand(dialect);
        List<long> answers = await ReadAsync(command, connection, "PRAGMA foreign_keys",
            reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return answers is [1];
    }

    private static ValueTask<List<T>> ReadAsync<T>(AccessCommand command, DbConnection connection, string text,
        Func<DbDataReader, T> read, CancellationToken cancellationToken) =>
        AccessQueries.ReadAsync(command, connection, null, text, read, cancellationToken);
}
