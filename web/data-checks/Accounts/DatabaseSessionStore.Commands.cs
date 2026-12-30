using System.Collections.ObjectModel;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class DatabaseSessionStore
{
    private const string Prune = "session-prune";
    private const string LockAccount = "session-lock";
    private const string Evict = "session-evict";
    private const string Put = "session-put";
    private const string Find = "session-find";
    private const string End = "session-end";
    private const string EndAll = "session-end-all";
    private const string ListSessions = "session-list";

    internal static IReadOnlyDictionary<string, string> Commands(RowProvider provider)
    {
        string lockAccount = provider switch
        {
            RowProvider.Sqlite => "select account_id from agni_accounts where account_id = @p1 and enabled = 1",
            RowProvider.Postgres => "select account_id from agni_accounts where account_id = @p1 and enabled = 1 for update",
            RowProvider.SqlServer => "select account_id from agni_accounts with (updlock, holdlock) where account_id = @p1 and enabled = 1",
            _ => throw new InvalidDataException("Unsupported session database."),
        };
        bool server = provider == RowProvider.SqlServer;
        const string fields = "fingerprint, account_id, created_ms, seen_ms, idle_ms, idle_until_ms, expires_ms";
        const string output = " output inserted.fingerprint, inserted.account_id, inserted.created_ms, inserted.seen_ms,"
            + " inserted.idle_ms, inserted.idle_until_ms, inserted.expires_ms";
        const string enabled = " and exists (select 1 from agni_accounts as a where a.account_id = agni_sessions.account_id and a.enabled = 1 and a.needs_two = agni_sessions.paired)";

        Dictionary<string, string> commands = new(StringComparer.Ordinal)
        {
            [Prune] = "delete from agni_sessions where idle_until_ms <= @p1 and session_id in ("
                + (server ? "select top (10)" : "select")
                + " session_id from agni_sessions where idle_until_ms <= @p1 order by idle_until_ms, session_id"
                + (server ? ")" : " limit 10)"),
            [LockAccount] = lockAccount,
            [Evict] = "delete from agni_sessions where account_id = @p1 and (select count(*) from agni_sessions where account_id = @p1) = 10"
                + " and session_id = (" + (server ? "select top (1)" : "select")
                + " session_id from agni_sessions where account_id = @p1"
                + " order by case when idle_until_ms <= @p2 then 0 else 1 end, created_ms, session_id"
                + (server ? ")" : " limit 1)"),
            [Put] = "insert into agni_sessions (account_id, fingerprint, slot, created_ms, seen_ms, idle_ms, idle_until_ms, expires_ms, paired)"
                + " select @p1, @p2, min(candidate.slot), @p3, @p3, @p4, @p3 + @p4, @p5, @p6"
                + " from (select 1 as slot union all select slot + 1 from agni_sessions where account_id = @p1 and slot < 10) as candidate"
                + " where not exists (select 1 from agni_sessions as used where used.account_id = @p1 and used.slot = candidate.slot)",
            [Find] = "update agni_sessions set seen_ms = case when seen_ms > @p2 then seen_ms else @p2 end,"
                + " idle_until_ms = case when seen_ms > @p2 then idle_until_ms when expires_ms - @p2 < idle_ms then expires_ms else @p2 + idle_ms end"
                + (server ? output : "")
                + " where fingerprint = @p1 and created_ms <= @p2 and idle_until_ms > @p2 and expires_ms > @p2" + enabled
                + (server ? "" : " returning " + fields),
            [End] = "delete from agni_sessions where fingerprint = @p1",
            [EndAll] = "delete from agni_sessions where account_id = @p1",
            [ListSessions] = (server ? "select top (10) " : "select ") + fields
                + " from agni_sessions where account_id = @p1 and created_ms <= @p2 and idle_until_ms > @p2 and expires_ms > @p2"
                + enabled + " order by created_ms, session_id" + (server ? "" : " limit 10"),
        };
        if (provider == RowProvider.Postgres)
        {
            foreach (string key in commands.Keys)
            {
                commands[key] = commands[key].Replace("@p", "$", StringComparison.Ordinal);
            }
        }

        return new ReadOnlyDictionary<string, string>(commands);
    }
}
