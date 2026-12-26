using System.Data.Common;

namespace Agni.Web.Access;

internal sealed partial class SqlAccessTransaction
{
    private const string CookieColumns = "k.key_id, k.created_at, k.sealed_key";

    public async ValueTask AddChallengeAsync(string digest, LoginChallenge challenge, DateTimeOffset expires,
        CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_sign_in_challenges (challenge_hash, person_number, challenge_version, network_counter_key, " +
            $"account_counter_key, expires_at) VALUES ({command.Text(digest)}, {command.Number(challenge.Person)}, " +
            $"{command.Version(challenge.ChallengeVersion)}, {command.Text(challenge.Attempts.Network)}, " +
            $"{command.Text(challenge.Attempts.Account)}, {command.Time(expires)})";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<LoginChallenge?> FindChallengeAsync(string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "SELECT c.person_number, c.challenge_version, c.network_counter_key, c.account_counter_key " +
            $"FROM {dialect.Table("agni_sign_in_challenges", "c", forUpdate: true)} WHERE c.challenge_hash = {command.Text(digest)} " +
            $"AND c.expires_at > {command.Time(now)}{dialect.Lock("c", forUpdate: true)}";
        return Single(await QueryAsync(command, text, reader => new LoginChallenge(AccessColumns.Number(reader, 0),
            AccessColumns.Version(reader, 1), new PasswordAttemptKeys(AccessColumns.Text(reader, 2), AccessColumns.Text(reader, 3))),
            cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask RemoveChallengeAsync(string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        await ChangeAsync(command, $"DELETE FROM agni_sign_in_challenges WHERE challenge_hash = {command.Text(digest)}", cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<AttemptWindow?> FindCounterAsync(string key, CancellationToken cancellationToken)
    {
        if (_counters.TryGetValue(key, out LockedCounter known))
            return known.Window;

        var command = Command();
        string text = $"SELECT n.tries, n.blocked_until, n.expires_at FROM {dialect.Table("agni_slow_down_counters", "n", forUpdate: true)} " +
            $"WHERE n.counter_key = {command.Text(key)}{dialect.Lock("n", forUpdate: true)}";
        List<LockedCounter> rows = await QueryAsync(command, text, reader => new LockedCounter(true, AccessColumns.Time(reader, 2) > now
            ? new AttemptWindow((int)AccessColumns.Number(reader, 0), AccessColumns.Time(reader, 1))
            : null), cancellationToken).ConfigureAwait(false);
        LockedCounter found = rows.Count > 0 ? rows[0] : default;
        _counters[key] = found;
        return found.Window;
    }

    public async ValueTask WriteCounterAsync(string key, AttemptWindow window, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        await FindCounterAsync(key, cancellationToken).ConfigureAwait(false);
        var command = Command();
        string text = _counters[key].Stored
            ? $"UPDATE agni_slow_down_counters SET tries = {command.Number(window.Tries)}, " +
                $"blocked_until = {command.Time(window.Until)}, expires_at = {command.Time(expires)} WHERE counter_key = {command.Text(key)}"
            : "INSERT INTO agni_slow_down_counters (counter_key, tries, blocked_until, expires_at) VALUES (" +
                $"{command.Text(key)}, {command.Number(window.Tries)}, {command.Time(window.Until)}, {command.Time(expires)})";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
        _counters[key] = new LockedCounter(true, window);
    }

    public async ValueTask RemoveCounterAsync(string key, CancellationToken cancellationToken)
    {
        var command = Command();
        await ChangeAsync(command, $"DELETE FROM agni_slow_down_counters WHERE counter_key = {command.Text(key)}", cancellationToken)
            .ConfigureAwait(false);
        _counters[key] = default;
    }

    public async ValueTask<CookieSigningKey?> FindCookieKeyAsync(string id, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {CookieColumns} FROM agni_cookie_keys k WHERE k.key_id = {command.Text(id)} " +
            $"AND k.expires_at > {command.Time(now)}";
        return Single(await QueryAsync(command, text, ReadCookieKey, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<CookieSigningKey?> FindNewestCookieKeyAsync(CancellationToken cancellationToken)
    {
        var command = Command();
        string moment = command.Time(now);
        string count = command.Number(1);
        string text = $"SELECT {dialect.First(count)}{CookieColumns} FROM agni_cookie_keys k WHERE k.expires_at > {moment} " +
            $"ORDER BY k.created_at DESC, k.key_id{dialect.Limit(count)}";
        List<CookieSigningKey> keys = await QueryAsync(command, text, ReadCookieKey, cancellationToken).ConfigureAwait(false);
        return keys.Count > 0 ? keys[0] : null;
    }

    public async ValueTask<IReadOnlyList<CookieSigningKey>> ListCookieKeysAsync(CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {CookieColumns} FROM agni_cookie_keys k WHERE k.expires_at > {command.Time(now)}";
        return await QueryAsync(command, text, ReadCookieKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask AddCookieKeyAsync(CookieSigningKey key, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_cookie_keys (key_id, sealed_key, created_at, expires_at) VALUES (" +
            $"{command.Text(key.Id)}, {command.Text(key.SealedKey)}, {command.Time(key.Created)}, {command.Time(expires)})";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask AddResetCodeAsync(string digest, PasswordReset reset, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_reset_codes (code_hash, person_number, credential_version, issued_at, expires_at) VALUES (" +
            $"{command.Text(digest)}, {command.Number(reset.Person)}, {command.Version(reset.CredentialVersion)}, " +
            $"{command.Time(reset.Issued)}, {command.Time(expires)})";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PasswordReset?> FindResetCodeAsync(string digest, bool forUpdate, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT r.person_number, r.credential_version, r.issued_at FROM {dialect.Table("agni_reset_codes", "r", forUpdate)} " +
            $"WHERE r.code_hash = {command.Text(digest)} AND r.expires_at > {command.Time(now)} AND r.used_at IS NULL" +
            dialect.Lock("r", forUpdate);
        return Single(await QueryAsync(command, text, reader => new PasswordReset(AccessColumns.Number(reader, 0),
            AccessColumns.Version(reader, 1), AccessColumns.Time(reader, 2)), cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask UseResetCodeAsync(string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"UPDATE agni_reset_codes SET used_at = {command.Time(now)} WHERE code_hash = {command.Text(digest)}";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> CountResetCodesAsync(long person, DateTimeOffset after, DateTimeOffset before,
        CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT COUNT(*) FROM agni_reset_codes r WHERE r.person_number = {command.Number(person)} " +
            $"AND r.issued_at > {command.Time(after)} AND r.issued_at < {command.Time(before)}";
        List<long> counts = await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return counts.Count > 0 ? (int)counts[0] : 0;
    }

    public async ValueTask<bool> HasLiveResetCodeAsync(long person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT COUNT(*) FROM agni_reset_codes r WHERE r.person_number = {command.Number(person)} " +
            $"AND r.expires_at > {command.Time(now)} AND r.used_at IS NULL";
        List<long> counts = await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return counts.Count > 0 && counts[0] > 0;
    }

    private static CookieSigningKey ReadCookieKey(DbDataReader reader) =>
        new(AccessColumns.Text(reader, 0), AccessColumns.Time(reader, 1), AccessColumns.Text(reader, 2));
}
