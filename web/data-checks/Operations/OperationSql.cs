using System.Collections.Frozen;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal static class ResultClaimSql
{
    internal const string Standard = """
        INSERT INTO agni_request_results
            (app_id, person_id, operation_id, number_id, content_id, expires_ms, answer)
        VALUES
            (@p1, @p2, @p3, @p4, @p5, @p6, NULL)
        ON CONFLICT (app_id, person_id, operation_id, number_id) DO NOTHING;
        """;

    internal const string SqlServer = """
        INSERT INTO agni_request_results
            (app_id, person_id, operation_id, number_id, content_id, expires_ms, answer)
        SELECT
            @p1, @p2, @p3, @p4, @p5, @p6, NULL
        WHERE NOT EXISTS
        (
            SELECT 1
            FROM agni_request_results WITH (UPDLOCK, HOLDLOCK)
            WHERE app_id = @p1
              AND person_id = @p2
              AND operation_id = @p3
              AND number_id = @p4
        );
        """;
}

internal static class ResultPruneSql
{
    internal const string Standard = """
        DELETE FROM agni_request_results
        WHERE app_id = @p1 AND answer IS NOT NULL
          AND expires_ms <= @now
          AND (app_id, person_id, operation_id, number_id) IN (
              SELECT app_id, person_id, operation_id, number_id
              FROM agni_request_results
              WHERE app_id = @p1 AND answer IS NOT NULL
                AND expires_ms <= @now
              ORDER BY expires_ms, app_id, person_id, operation_id, number_id
              LIMIT 32
          );
        """;

    internal const string SqlServer = """
        WITH expired AS (
            SELECT TOP (32) app_id, person_id, operation_id, number_id, expires_ms
            FROM agni_request_results
            WHERE app_id = @p1 AND answer IS NOT NULL
              AND expires_ms <= @now
            ORDER BY expires_ms, app_id, person_id, operation_id, number_id
        )
        DELETE FROM expired;
        """;
}

internal static class QuotaSql
{
    internal const string Reserve = """
        UPDATE agni_file_quota
        SET used_bytes = used_bytes + @p3
        WHERE app_id = @p1
          AND person_id = @p2
          AND CASE
                WHEN @p3 < 0 THEN 0
                WHEN used_bytes < 0 THEN 0
                WHEN maximum_bytes < used_bytes THEN 0
                WHEN @p3 <= maximum_bytes - used_bytes THEN 1
                ELSE 0
              END = 1
        """;

    internal const string Release = """
        UPDATE agni_file_quota
        SET used_bytes = used_bytes - @p3
        WHERE app_id = @p1
          AND person_id = @p2
          AND maximum_bytes >= 0
          AND @p3 >= 0
          AND used_bytes >= @p3
        """;
}

internal static class FileEntrySql
{
    internal const string Insert = """
        INSERT INTO agni_file_entries (app_id, person_id, file_id, byte_count, content_id, ready)
        VALUES (@p1, @p2, @p3, @p4, @p5, 0)
        """;

    internal const string Confirm = """
        UPDATE agni_file_entries
        SET ready = 1
        WHERE app_id = @p1
          AND person_id = @p2
          AND file_id = @p3
          AND byte_count = @p4
          AND content_id = @p5
          AND ready = 0
        """;

    internal const string Forget = """
        DELETE FROM agni_file_entries
        WHERE app_id = @p1
          AND person_id = @p2
          AND file_id = @p3
          AND byte_count = @p4
          AND content_id = @p5
          AND ready = @p6
        """;
}

internal static class OperationSql
{
    internal static FrozenDictionary<string, string> Propose(RowProvider provider)
    {
        bool ms = provider == RowProvider.SqlServer;
        string now = ReviewedAccountService.DatabaseMilliseconds(provider);
        const string request = " where app_id=@p1 and person_id=@p2 and operation_id=@p3 and number_id=@p4 and content_id=@p5 and expires_ms=@p6";
        const string file = " where app_id=@p1 and person_id=@p2 and file_id=@p3";
        const string match = file + " and byte_count=@p4 and content_id=@p5";
        var statements = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["claim"] = ms ? ResultClaimSql.SqlServer : ResultClaimSql.Standard,
            ["save"] = "update agni_request_results set answer=@p7" + request + " and answer is null and expires_ms > " + now,
            ["read"] = "select answer from agni_request_results" + request + " and answer is not null and expires_ms > " + now,
            ["prune"] = (ms ? ResultPruneSql.SqlServer : ResultPruneSql.Standard).Replace("@now", now, StringComparison.Ordinal),
            ["reserve"] = QuotaSql.Reserve,
            ["release"] = QuotaSql.Release,
            ["stage"] = FileEntrySql.Insert,
            ["publish"] = FileEntrySql.Confirm,
            ["withdraw"] = "update agni_file_entries set ready=2" + match + " and ready=@p6",
            ["forget"] = FileEntrySql.Forget,
            ["unfinished"] = (ms ? "select top (32) " : "select ")
                + "file_id,byte_count,content_id,ready from agni_file_entries"
                + " where app_id=@p1 and person_id=@p2 and ready in (0,2) and file_id>@p3 order by file_id"
                + (ms ? "" : " limit 32"),
            ["entry"] = "select byte_count,content_id,ready from agni_file_entries" + file,
        };
        return statements.ToFrozenDictionary(pair => pair.Key, pair => provider == RowProvider.Postgres
            ? pair.Value.Replace("@p", "$", StringComparison.Ordinal) : pair.Value, StringComparer.Ordinal);
    }
}
