using System.Collections.Frozen;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ReviewedAccountService
{
    private static FrozenDictionary<string, string> Commands(RowProvider provider)
    {
        const string eligible = "enabled = 1 and invite_hash = @p1 and invite_ms > @p2 and invite_ms <= @p3"
            + " and not exists (select 1 from agni_devices d where d.account_id = agni_accounts.account_id)";
        Dictionary<string, string> sql = new(StringComparer.Ordinal)
        {
            ["check-active"] = "select a.account_id, a.account_name from agni_accounts a join agni_sessions s on s.account_id = a.account_id"
                + " where s.fingerprint = @p1 and s.created_ms <= @p2 and s.idle_until_ms > @p2 and s.expires_ms > @p2"
                + " and a.enabled = 1 and a.needs_two = s.paired",
            ["account"] = "select account_name from agni_accounts where account_id = @p1 and enabled = 1",
            ["invitation"] = "select account_id, account_name, needs_two from agni_accounts where " + eligible,
            ["credential"] = "select a.account_id, a.account_name, a.needs_two, d.data_json from agni_accounts a"
                + " join agni_devices d on d.account_id = a.account_id where a.enabled = 1 and d.credential_hash = @p1"
                + " and (a.needs_two = 0 or d.physical_id > 0)",
            ["mode"] = "select needs_two from agni_accounts where account_id = @p1 and enabled = 1",
            ["pair"] = "select d.device_id from agni_devices d join agni_devices e on d.account_id = e.account_id"
                + " where d.account_id = @p1 and d.credential_hash = @p2 and e.credential_hash = @p3"
                + " and d.physical_id > 0 and e.physical_id > 0 and d.physical_id <> e.physical_id",
            ["accepted"] = "update agni_accounts set delivered_ms = @p1 where recovery_id = @p2 and delivered_ms is null"
                + " and exists (select 1 from agni_messages m where m.account_id = agni_accounts.account_id"
                + " and m.event_kind = 'recovery-requested' and m.event_id = @p2)",
            ["consume"] = "update agni_accounts set invite_hash = null, invite_ms = null where account_id = @p1"
                + " and enabled = 1 and invite_hash = @p2 and invite_ms > @p3 and invite_ms <= @p4"
                + " and not exists (select 1 from agni_devices where account_id = @p1)",
            ["register"] = "insert into agni_devices (account_id, credential_hash, data_json, version_hash) values (@p1, @p2, @p3, @p4)",
            ["verify"] = "update agni_devices set data_json = @p1, version_hash = @p2"
                + " where account_id = @p3 and credential_hash = @p4 and version_hash = @p5",
            ["end-other"] = "delete from agni_sessions where account_id = @p1 and fingerprint = @p2 and fingerprint <> @p3"
                + " and idle_until_ms > @p4 and expires_ms > @p4 and exists (select 1 from agni_sessions s"
                + " where s.account_id = @p1 and s.fingerprint = @p3 and s.idle_until_ms > @p4 and s.expires_ms > @p4)"
                + " and exists (select 1 from agni_accounts a where a.account_id = @p1 and a.enabled = 1)",
            ["active"] = "select session_id from agni_sessions"
                + (provider == RowProvider.SqlServer ? " with (updlock, holdlock)" : "")
                + " where account_id = @p1 and fingerprint = @p2 and idle_until_ms > @p3 and expires_ms > @p3"
                + (provider == RowProvider.Postgres ? " for update" : ""),
            ["devices"] = provider == RowProvider.SqlServer
                ? "select top (32) device_id from agni_devices where account_id = @p1 order by device_id"
                : "select device_id from agni_devices where account_id = @p1 order by device_id limit 32",
            ["remove"] = "delete from agni_devices where account_id = @p1 and device_id = @p2"
                + " and exists (select 1 from agni_devices where account_id = @p1 and device_id <> @p2)",
            ["notice"] = "insert into agni_messages (event_id, account_id, at_ms, event_kind, state, attempts) values (@p1, @p2, @p3, @p4, 0, 0)",
            ["recipient"] = "select a.account_id, a.recipient, m.event_kind from agni_messages m"
                + " join agni_accounts a on a.account_id = m.account_id where m.event_id = @p1 and m.state = 1 and m.attempts = @p2",
            ["notice-slot"] = ReserveNoticeSlot(provider),
            ["claim"] = "update agni_messages set state = 1, attempts = attempts + 1 where event_id = @p1 and state = 0 and attempts = @p2",
            ["notice-prune"] = PruneNotices(provider),
            ["outcome"] = "update agni_messages set state = @p1, confirmed_ms = case when @p1 = 2 then "
                + DatabaseMilliseconds(provider) + " else null end where event_id = @p2 and state = 1 and attempts = @p3",
            ["pending"] = provider == RowProvider.SqlServer
                ? "select top (1) event_id, attempts from agni_messages where state = 0 and attempts < @p1 order by at_ms, event_id"
                : "select event_id, attempts from agni_messages where state = 0 and attempts < @p1 order by at_ms, event_id limit 1",
        };
        AddBrowserCommands(sql, provider);
        if (provider == RowProvider.Postgres)
        {
            foreach (string name in sql.Keys)
            {
                sql[name] = sql[name].Replace("@p", "$", StringComparison.Ordinal);
            }
        }

        foreach (var (name, text) in DatabaseSessionStore.Commands(provider))
        {
            sql.Add(name, text);
        }

        return sql.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal static string DatabaseMilliseconds(RowProvider provider) => provider switch
    {
        RowProvider.Sqlite => "(cast(strftime('%s','now') as integer) * 1000 + cast(substr(strftime('%f','now'),4,3) as integer))",
        RowProvider.Postgres => "cast(floor(extract(epoch from statement_timestamp()) * 1000) as bigint)",
        RowProvider.SqlServer => "datediff_big(millisecond, cast('19700101' as datetime2), sysutcdatetime())",
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    private static string PruneNotices(RowProvider provider)
    {
        string eligible = " where m.state = 2 and m.confirmed_ms >= 0 and m.confirmed_ms <= "
            + DatabaseMilliseconds(provider) + " - 7776000000"
            + " and not exists (select 1 from agni_accounts a where a.recovery_id = m.event_id)"
            + " order by m.confirmed_ms, m.event_id";
        const string delete = "delete from agni_messages where event_id in (select m.event_id from agni_messages m";
        return provider switch
        {
            RowProvider.Sqlite => delete + eligible + " limit 32)",
            RowProvider.Postgres => "with expired as materialized (select m.event_id from agni_messages m"
                + eligible + " limit 32 for update of m skip locked)"
                + " delete from agni_messages using expired where agni_messages.event_id = expired.event_id",
            RowProvider.SqlServer => "with expired as (select top (32) m.event_id from agni_messages m with (updlock)"
                + eligible + ") delete from expired",
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        };
    }

    private static string ReserveNoticeSlot(RowProvider provider)
    {
        string now = DatabaseMilliseconds(provider);
        const string order = " order by available_ms, slot_id";
        const string take = "update agni_notice_slots set available_ms = ";
        const string eligible = " where slot_id <= @p1 and available_ms <= ";
        return provider switch
        {
            RowProvider.Sqlite => take + now + " + 60000 where slot_id = (select slot_id from agni_notice_slots"
                + eligible + now + order + " limit 1)",
            RowProvider.Postgres => take + now + " + 60000 where slot_id = (select slot_id from agni_notice_slots"
                + eligible + now + order + " limit 1 for update skip locked)",
            RowProvider.SqlServer => take + now + " + 60000 where slot_id = (select top (1) slot_id from agni_notice_slots"
                + eligible + now + order + ") and available_ms <= " + now,
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        };
    }
}
