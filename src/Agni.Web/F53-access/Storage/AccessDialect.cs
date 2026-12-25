using System.Data;
using System.Data.Common;

namespace Agni.Web.Access;

internal sealed class AccessDialect
{
    private AccessDialect(AccessDatabase database) => Database = database;

    internal AccessDatabase Database { get; }

    internal string Engine => Database switch
    {
        AccessDatabase.PostgreSql => "postgresql",
        AccessDatabase.SqlServer => "sqlserver",
        _ => "sqlite"
    };

    internal IsolationLevel Isolation => Database == AccessDatabase.Sqlite ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted;

    internal static AccessDialect For(AccessDatabase database) =>
        Enum.IsDefined(database) ? new AccessDialect(database) : throw new ArgumentOutOfRangeException(nameof(database));

    internal string Marker(int number) => Database == AccessDatabase.PostgreSql ? $"${number}" : $"@p{number}";

    internal bool NamesParameters => Database != AccessDatabase.PostgreSql;

    internal string Table(string name, string alias, bool forUpdate) =>
        forUpdate && Database == AccessDatabase.SqlServer ? $"{name} {alias} WITH (UPDLOCK, HOLDLOCK, ROWLOCK)" : $"{name} {alias}";

    internal string Lock(string alias, bool forUpdate) =>
        forUpdate && Database == AccessDatabase.PostgreSql ? $" FOR UPDATE OF {alias}" : "";

    internal string Output(string prefix, string column) =>
        Database == AccessDatabase.SqlServer ? $" OUTPUT {prefix}.{column}" : "";

    internal string Returning(string column) =>
        Database == AccessDatabase.SqlServer ? "" : $" RETURNING {column}";

    internal string First(string count) => Database == AccessDatabase.SqlServer ? $"TOP ({count}) " : "";

    internal string Limit(string count) => Database == AccessDatabase.SqlServer ? "" : $" LIMIT {count}";

    internal string ExpiredPortion(string table, string key, string now, string count) => Database switch
    {
        AccessDatabase.SqlServer =>
            $"DELETE TOP ({count}) FROM {table} WITH (READPAST, ROWLOCK) WHERE expires_at <= {now}",
        AccessDatabase.PostgreSql =>
            $"DELETE FROM {table} WHERE {key} IN (SELECT x.{key} FROM {table} x WHERE x.expires_at <= {now} LIMIT {count} FOR UPDATE SKIP LOCKED)",
        _ =>
            $"DELETE FROM {table} WHERE {key} IN (SELECT x.{key} FROM {table} x WHERE x.expires_at <= {now} LIMIT {count})"
    };

    internal bool IsRetryable(Exception error)
    {
        if (error is not DbException database)
            return false;

        return Database switch
        {
            AccessDatabase.PostgreSql => database.SqlState is "40001" or "40P01" or "23505",
            AccessDatabase.SqlServer => Code(database, "Number") is 1205 or 2601 or 2627 or 3960,
            _ => Code(database, "SqliteErrorCode") is 5 or 6 || Code(database, "SqliteExtendedErrorCode") is 1555 or 2067
        };
    }

    internal bool QuotesValues(DbException error) =>
        Database == AccessDatabase.SqlServer && Code(error, "Number") is 2601 or 2627 or 2628 or 8152;

    private static int Code(DbException error, string property) =>
        error.GetType().GetProperty(property)?.GetValue(error) is int code ? code : -1;
}
