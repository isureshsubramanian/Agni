using System.Buffers.Text;
using System.Collections.Frozen;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class ReviewedRecoveryService
{
    private const string Requested = "recovery-requested";
    private const string Cancelled = "recovery-cancelled";
    private const string Handover = "recovery-handover";
    private const long WaitingPeriodMs = 86_400_000;
    private readonly RowProvider provider;
    private readonly OpenDataConnectionAsync open;
    private readonly TimeProvider time;
    private readonly FrozenDictionary<string, string> commands;

    private ReviewedRecoveryService(RowProvider provider, OpenDataConnectionAsync open, TimeProvider time)
    {
        this.provider = provider;
        this.open = open;
        this.time = time;
        commands = Commands(provider);
    }

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => Commands(Engine(engine));

    public static ReviewedRecoveryService? Open(string engine, IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open) =>
        Open(engine, reviewed, open, TimeProvider.System);

    internal static ReviewedRecoveryService? Open(string engine, IReadOnlyDictionary<string, string> reviewed,
        OpenDataConnectionAsync open, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(time);
        ReviewedRecoveryService service = new(Engine(engine), open, time);
        return reviewed.Count == service.commands.Count && reviewed.All(item =>
            service.commands.TryGetValue(item.Key, out string? text) && text == item.Value) ? service : null;
    }

    private static RowProvider Engine(string engine) =>
        Enum.TryParse(engine, out RowProvider selected) && Enum.IsDefined(selected) && selected.ToString() == engine
            ? selected : throw new ArgumentException("Unsupported recovery database.", nameof(engine));

    private static FrozenDictionary<string, string> Commands(RowProvider provider)
    {
        var sessions = DatabaseSessionStore.Commands(provider);
        Dictionary<string, string> sql = new(StringComparer.Ordinal)
        {
            ["recovery-lock"] = sessions["session-lock"],
            [Requested] = "update agni_accounts set recovery_id = @p2, delivered_ms = null, invite_hash = null, invite_ms = null"
                + " where account_id = @p1 and enabled = 1 and recovery_id is null and delivered_ms is null"
                + " and exists (select 1 from agni_devices where account_id = @p1)",
            [Cancelled] = "update agni_accounts set recovery_id = null, delivered_ms = null"
                + " where account_id = @p1 and enabled = 1 and recovery_id = @p2",
            [Handover] = "update agni_accounts set recovery_id = null, delivered_ms = null, invite_hash = @p3, invite_ms = @p4"
                + " where account_id = @p1 and enabled = 1 and recovery_id = @p2 and delivered_ms >= 0 and delivered_ms <= @p5",
            ["recovery-end-sessions"] = sessions["session-end-all"],
            ["recovery-remove-devices"] = "delete from agni_devices where account_id = @p1",
            ["recovery-notice"] = "insert into agni_messages (event_id, account_id, at_ms, event_kind, state, attempts)"
                + " values (@p1, @p2, @p3, @p4, 0, 0)",
            ["witness-pair"] = "update agni_devices set physical_id = case when device_id = @p2 then 1 else 2 end"
                + " where account_id = @p1 and device_id in (@p2, @p3) and physical_id is null"
                + " and (select count(*) from agni_devices where account_id = @p1) = 2"
                + " and exists (select 1 from agni_accounts where account_id = @p1 and enabled = 1 and needs_two = 1"
                + " and recovery_id is null and delivered_ms is null)",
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

    public async Task<string?> BeginAsync(long person, bool identityCheckedInPerson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!identityCheckedInPerson || person <= 0)
        {
            return null;
        }

        string reference = Guid.NewGuid().ToString("N");
        return await ChangeAsync(person, reference, Requested, null, cancellationToken).ConfigureAwait(false) ? reference : null;
    }

    public Task<bool> CancelAsync(long person, string reference, CancellationToken cancellationToken) =>
        ChangeAsync(person, reference, Cancelled, null, cancellationToken);

    public async Task<string?> HandoverAsync(long person, string reference, bool identityRecheckedInPerson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!identityRecheckedInPerson || person <= 0 || !IsReference(reference))
        {
            return null;
        }

        byte[] random = RandomNumberGenerator.GetBytes(32);
        byte[] invitation = Base64Url.EncodeToUtf8(random);
        CryptographicOperations.ZeroMemory(random);
        try
        {
            return await ChangeAsync(person, reference, Handover, SHA256.HashData(invitation), cancellationToken).ConfigureAwait(false)
                ? Encoding.UTF8.GetString(invitation) : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(invitation);
        }
    }

    public Task<bool> WitnessPairAsync(long person, long firstDevice, long secondDevice, bool witnessedInPerson,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!witnessedInPerson || person <= 0 || firstDevice <= 0 || secondDevice <= 0 || firstDevice == secondDevice)
        {
            return Task.FromResult(false);
        }

        return LockedAsync(person, async (db, tx, stop) =>
            await ExecuteAsync(db, tx, "witness-pair", [person, firstDevice, secondDevice], stop).ConfigureAwait(false) == 2, cancellationToken);
    }

    private static bool IsReference(string reference) =>
        reference is { Length: 32 } && Guid.TryParseExact(reference, "N", out Guid id) && id != Guid.Empty && id.ToString("N") == reference;

    private Task<bool> ChangeAsync(long person, string reference, string operation, byte[]? hash, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (person <= 0 || !IsReference(reference))
        {
            return Task.FromResult(false);
        }

        return LockedAsync(person, async (db, tx, stop) =>
        {
            long now = time.GetUtcNow().ToUnixTimeMilliseconds();
            object[] values = hash is null ? [person, reference] : [person, reference, hash, now, now - WaitingPeriodMs];
            if (now < 0 || await ExecuteAsync(db, tx, operation, values, stop).ConfigureAwait(false) != 1)
            {
                return false;
            }

            if (operation == Handover
                && (await ExecuteAsync(db, tx, "recovery-end-sessions", [person], stop).ConfigureAwait(false) is < 0 or > SessionTokens.MaxSessionsPerPerson
                    || await ExecuteAsync(db, tx, "recovery-remove-devices", [person], stop).ConfigureAwait(false) < 0))
            {
                return false;
            }

            string eventId = operation == Requested ? reference : Guid.NewGuid().ToString("N");
            return await ExecuteAsync(db, tx, "recovery-notice", [eventId, person, now, operation], stop).ConfigureAwait(false) == 1;
        }, cancellationToken);
    }

    private async Task<int> ExecuteAsync(DbConnection db, DbTransaction tx, string name, object[] values, CancellationToken cancellationToken)
    {
        await using DbCommand command = DatabaseCommands.Prepare(db, tx, provider, commands[name], values);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> LockedAsync(long person, Func<DbConnection, DbTransaction, CancellationToken, Task<bool>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (DbCommand command = DatabaseCommands.Prepare(db, tx, provider, commands["recovery-lock"], [person]))
            {
                if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long owner || owner != person)
                {
                    return false;
                }
            }

            if (!await action(db, tx, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception problem) when (problem is DbException or InvalidDataException or InvalidOperationException or IOException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }
}
