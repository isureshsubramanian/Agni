using System.Collections.Frozen;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ReviewedProgramNotices
{
    internal static readonly TimeSpan Advance = TimeSpan.FromDays(7);

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => Commands(Engine(engine));

    private static RowProvider Engine(string name) =>
        Enum.TryParse(name, out RowProvider provider) && Enum.IsDefined(provider) && provider.ToString() == name
            ? provider : throw new ArgumentException("Unsupported program notice database.", nameof(name));

    private static FrozenDictionary<string, string> Commands(RowProvider provider)
    {
        bool server = provider == RowProvider.SqlServer;
        string now = ReviewedAccountService.DatabaseMilliseconds(provider);
        string ticks = "(" + now + " * 10000 + 621355968000000000)";
        string due = "closed = 0 and issued_ticks <= " + ticks + " and expires_ticks > " + ticks
            + " and expires_ticks <= " + ticks + " + " + Advance.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string pending = "key_id, notice_attempts from agni_program_keys where notice_state = 0 and " + due
            + " and notice_attempts < @p1 order by expires_ticks, key_id";
        const string held = "key_id, notice_at_ms, notice_attempts from agni_program_keys"
            + " where notice_state = 1 and key_id > @p1 order by key_id";
        string confirmed = "notice_state = 2 and notice_at_ms <= " + now + " - 7776000000";
        string stale = " from agni_program_keys where " + confirmed + " order by notice_at_ms, key_id";
        Dictionary<string, string> sql = new(StringComparer.Ordinal)
        {
            ["pending"] = server ? "select top (1) " + pending : "select " + pending + " limit 1",
            ["claim"] = "update agni_program_keys set notice_state = 1, notice_attempts = notice_attempts + 1, notice_at_ms = "
                + now + " where key_id = @p1 and notice_state = 0 and notice_attempts = @p2 and " + due,
            ["notice-slot"] = ReviewedAccountService.ProposedCommands(provider.ToString())["notice-slot"],
            ["recipient"] = "select program_id, expires_ticks from agni_program_keys where key_id = @p1"
                + " and notice_state = 1 and notice_attempts = @p2 and " + due,
            ["outcome"] = "update agni_program_keys set notice_state = @p1, notice_at_ms = case when @p1 = 2 then "
                + now + " else null end where key_id = @p2 and notice_state = 1 and notice_attempts = @p3",
            ["held"] = server ? "select top (32) " + held : "select " + held + " limit 32",
            ["notice-prune"] = "update agni_program_keys set notice_attempts = 0, notice_at_ms = null where "
                + confirmed + " and key_id in (" + (server ? "select top (32) key_id" + stale : "select key_id" + stale + " limit 32") + ")",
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
