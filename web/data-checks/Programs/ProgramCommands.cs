using System.Collections.Frozen;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class ProgramStore
{
    internal static FrozenDictionary<string, string> ProposedCommands(RowProvider provider)
    {
        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        const string target = " from agni_program_keys where key_id = @p1 and program_id = @p2";
        const string columns = "review_id, reviewed_by, reviewed_ticks, issued_ticks, expires_ticks, definition";
        const string expired = " from agni_program_keys where closed = 1 and notice_state <> 1 and expires_ticks <= @p1 order by expires_ticks, key_id";
        string now = ReviewedAccountService.DatabaseMilliseconds(provider);
        string eligible = " from agni_program_requests where expires_ms <= " + now
            + " order by expires_ms, program_id, request_number";
        const string insert = "insert into agni_program_requests (program_id, request_number, expires_ms)"
            + " select program_id, @p4, @p5" + target + " and closed = 0 and review_id = @p3";
        string claim = insert + " and " + now + " >= @p6 and " + now + " < @p5"
            + " and expires_ticks > (" + now + " * 10000 + 621355968000000000)";
        Dictionary<string, string> sql = new(StringComparer.Ordinal)
        {
            ["claim"] = claim + (provider == RowProvider.SqlServer
                ? " and not exists (select 1 from agni_program_requests with (updlock, holdlock) where program_id = @p2 and request_number = @p4)"
                : " on conflict (program_id, request_number) do nothing"),
            ["prune-requests"] = provider == RowProvider.SqlServer
                ? "with expired as (select top (32) *" + eligible + ") delete from expired"
                : "delete from agni_program_requests where (program_id, request_number) in (select program_id, request_number"
                    + eligible + " limit 32)",
            ["issue"] = "insert into agni_program_keys (key_id, program_id, " + columns
                + ", closed) values (@p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, 0)",
            ["load"] = "select " + columns + target + " and closed = 0",
            ["active"] = "select 1" + target + " and closed = 0 and review_id = @p3 and issued_ticks = @p4 and expires_ticks = @p5",
            ["cancel"] = "update agni_program_keys set closed = 1 where key_id = @p1 and program_id = @p2 and closed = 0",
            ["closed"] = "select 1" + target + " and closed = 1",
            ["prune"] = "delete from agni_program_keys where closed = 1 and notice_state <> 1 and expires_ticks <= @p1 and key_id in ("
                + (provider == RowProvider.SqlServer ? "select top (32) key_id" + expired : "select key_id" + expired + " limit 32") + ")",
        };
        if (provider == RowProvider.Postgres)
        {
            foreach (string name in sql.Keys)
            {
                sql[name] = sql[name].Replace("@p", "$", StringComparison.Ordinal);
            }
        }

        return sql.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
