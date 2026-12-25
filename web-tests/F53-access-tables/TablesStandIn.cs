using System.Data.Common;
using Agni.Tests.DatabaseGroup;
using Agni.Web.Access;

namespace Agni.Web.Tests.Tables;

internal sealed class TablesStandIn
{
    private int _failures;

    internal TablesStandIn(AccessDatabase database)
    {
        Database = database;
        Pretend.Read = Answer;
        Pretend.Change = Changed;
    }

    internal AccessDatabase Database { get; }

    internal PretendDatabase Pretend { get; } = new();

    internal HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

    internal List<(string Table, string Column)> Extra { get; } = [];

    internal long Version { get; set; } = 1;

    internal long ForeignKeys { get; set; } = 1;

    internal int ChangedRows { get; set; } = 1;

    internal List<string> Alive { get; } = [];

    internal object?[]? Counter { get; set; }

    internal Func<object?[]>? Session { get; set; }

    internal object?[]? CookieKey { get; set; }

    internal bool Silent { get; set; }

    internal Func<Exception>? Failure { get; set; }

    internal int FailureCount { get; set; }

    internal Task<SqlAccessStore> OpenAsync(TimeProvider clock, CancellationToken cancellationToken, bool background = false) =>
        SqlAccessStore.OpenAsync(Database, Pretend, "Data Source=pretend", clock, background, cancellationToken);

    internal PretendDatabase.Execution[] Commands() => [.. Pretend.Commands];

    private DbDataReader Answer(PretendDatabase.Execution execution)
    {
        string text = execution.Text;
        if (text.Contains("information_schema", StringComparison.OrdinalIgnoreCase) || text.Contains("pragma_table_info", StringComparison.Ordinal))
        {
            object?[][] rows = [.. AccessTables.Tables.SelectMany(table => table.Columns.Select(column => (table.Name, column)))
                .Where(pair => !Missing.Contains(pair.Name) && !Missing.Contains(pair.Name + "." + pair.column))
                .Concat(Extra).Select(pair => new object?[] { pair.Item1, pair.Item2 })];
            return PretendDatabase.Rows(["table", "column"], rows);
        }

        if (text.Contains("FROM agni_schema_version", StringComparison.Ordinal))
            return PretendDatabase.Rows(["version"], new object?[] { Version });

        if (text.StartsWith("PRAGMA foreign_keys", StringComparison.Ordinal))
            return PretendDatabase.Rows(["foreign_keys"], new object?[] { ForeignKeys });

        if (text.Contains("person_number", StringComparison.Ordinal) && text.StartsWith("INSERT INTO agni_people", StringComparison.Ordinal))
            return PretendDatabase.Rows(["person_number"], new object?[] { 41L });

        if (Counter is not null && text.StartsWith("SELECT n.tries", StringComparison.Ordinal))
            return PretendDatabase.Rows(["tries", "blocked_until", "expires_at"], Counter);

        if (CookieKey is not null && text.Contains("FROM agni_cookie_keys", StringComparison.Ordinal))
            return PretendDatabase.Rows(["id", "created", "key"], CookieKey);

        if (Session is not null && text.StartsWith("SELECT s.session_hash, s.person_number", StringComparison.Ordinal))
            return PretendDatabase.Rows(["hash", "number", "id", "started", "used", "pending", "version", "until"], Session());

        if (Silent && text.StartsWith("SELECT s.session_hash FROM agni_sessions", StringComparison.Ordinal))
            throw new PretendDatabase.Failure("lost", 10);

        if (text.StartsWith("SELECT s.session_hash FROM agni_sessions", StringComparison.Ordinal))
            return PretendDatabase.Rows(["session_hash"], [.. Alive.Select(digest => new object?[] { digest })]);

        if (text.StartsWith("DELETE FROM agni_sessions", StringComparison.Ordinal))
            return PretendDatabase.Rows(["expires_at"], new object?[] { long.MaxValue });

        if (text.StartsWith("SELECT COUNT(*)", StringComparison.Ordinal))
            return PretendDatabase.Rows(["count"], new object?[] { 0L });

        return PretendDatabase.Rows(["nothing"]);
    }

    private int Changed(PretendDatabase.Execution execution)
    {
        if (Failure is not null && _failures < FailureCount)
        {
            _failures++;
            throw Failure();
        }

        return ChangedRows;
    }
}
