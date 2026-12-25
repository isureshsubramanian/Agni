using System.Data.Common;

namespace Agni.Web.Access;

internal sealed partial class SqlAccessTransaction
{
    public async ValueTask<SessionEntry?> FindSessionAsync(string digest, bool forUpdate, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "SELECT s.session_hash, s.person_number, p.person_id, s.started_at, s.used_at, " +
            "s.pending_phone, s.pending_phone_version, s.pending_phone_until " +
            $"FROM {dialect.Table("agni_sessions", "s", forUpdate)} JOIN agni_people p ON p.person_number = s.person_number " +
            $"WHERE s.session_hash = {command.Text(digest)} AND s.expires_at > {command.Time(now)}{dialect.Lock("s", forUpdate)}";
        return Single(await QueryAsync(command, text, ReadSession, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask AddSessionAsync(SessionEntry session, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_sessions (session_hash, person_number, started_at, used_at, expires_at) VALUES (" +
            $"{command.Text(session.Digest)}, {command.Number(session.Person)}, {command.Time(session.Started)}, " +
            $"{command.Time(session.Used)}, {command.Time(expires)})";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> TouchSessionAsync(string digest, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var command = Command();
        string moment = command.Time(now);
        string text = $"UPDATE agni_sessions SET used_at = {moment}, expires_at = {command.Time(expires)} " +
            $"WHERE session_hash = {command.Text(digest)} AND expires_at > {moment} " +
            $"AND used_at <= {command.Time(now - TimeSpan.FromMinutes(1))}";
        return await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask SetPendingPhoneAsync(string digest, PendingPhone? pending, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"UPDATE agni_sessions SET pending_phone = {command.Text(pending?.SealedPhone)}, " +
            $"pending_phone_version = {command.Text(pending?.CredentialVersion.ToString("N"))}, " +
            $"pending_phone_until = {command.Number(pending is null ? null : AccessTime.Stored(pending.Until))} " +
            $"WHERE session_hash = {command.Text(digest)} AND expires_at > {command.Time(now)}";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> RemoveSessionAsync(string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"DELETE FROM agni_sessions{dialect.Output("DELETED", "expires_at")} " +
            $"WHERE session_hash = {command.Text(digest)}{dialect.Returning("expires_at")}";
        List<long> removed = await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        if (removed.Count > 0)
            _endedSessions.Add(digest);

        return removed.Any(expires => expires > AccessTime.Stored(now));
    }

    public async ValueTask RemoveSessionsAsync(long person, string? keep, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"DELETE FROM agni_sessions{dialect.Output("DELETED", "session_hash")} " +
            $"WHERE person_number = {command.Number(person)}" +
            (keep is null ? "" : $" AND session_hash <> {command.Text(keep)}") +
            dialect.Returning("session_hash");
        _endedSessions.AddRange(await QueryAsync(command, text, reader => AccessColumns.Text(reader, 0), cancellationToken).ConfigureAwait(false));
    }

    public CancellationToken WatchSession(string digest) => watches.Watch(digest);

    public void EndWatch(string digest) => _endedSessions.Add(digest);

    private SessionEntry ReadSession(DbDataReader reader)
    {
        string? sealedPhone = AccessColumns.MaybeText(reader, 5);
        string? version = AccessColumns.MaybeText(reader, 6);
        long? until = AccessColumns.MaybeNumber(reader, 7);
        PendingPhone? pending = sealedPhone is not null && version is not null && until > AccessTime.Stored(now)
            ? new PendingPhone(sealedPhone, Guid.ParseExact(version, "N"), AccessTime.Read(until.Value))
            : null;
        return new SessionEntry(AccessColumns.Text(reader, 0), AccessColumns.Number(reader, 1), AccessColumns.Version(reader, 2),
            AccessColumns.Time(reader, 3), AccessColumns.Time(reader, 4), pending);
    }
}
