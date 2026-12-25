using System.Collections.Immutable;
using System.Data.Common;

namespace Agni.Web.Access;

internal static class AccessCleanup
{
    internal const int Portion = 200;

    internal static ImmutableArray<(string Table, string Key)> Expiring { get; } =
    [
        ("agni_sessions", "session_hash"),
        ("agni_sign_in_challenges", "challenge_hash"),
        ("agni_slow_down_counters", "counter_key"),
        ("agni_cookie_keys", "key_id"),
        ("agni_reset_codes", "code_hash"),
        ("agni_program_keys", "key_hash"),
    ];

    internal static async ValueTask<CleanupResult> RunAsync(AccessDialect dialect, DbConnection connection, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        int removed = 0;
        bool more = false;
        foreach (var (table, key) in Expiring)
        {
            var command = new AccessCommand(dialect);
            string text = dialect.ExpiredPortion(table, key, command.Time(now), command.Number(Portion));
            int count = await AccessQueries.ChangeAsync(command, connection, null, text, cancellationToken).ConfigureAwait(false);
            removed += Math.Max(count, 0);
            more |= count >= Portion;
        }

        return new CleanupResult(removed, more);
    }
}
