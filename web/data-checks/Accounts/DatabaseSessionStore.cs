using System.Data.Common;
using System.Globalization;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class DatabaseSessionStore(RowProvider provider, OpenDataConnectionAsync open, TimeProvider time) : ISessionStore
{
    private static readonly long LongestMs = CookieAlphabet.MaxLifetime.Ticks / TimeSpan.TicksPerMillisecond;
    private readonly IReadOnlyDictionary<string, string> commands = Commands(provider);

    public async Task PutAsync(SessionInfo session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(session);
        long account = Account(session.Person);
        session = session with { Fingerprint = Fingerprint(session.Fingerprint) };
        Validate(session);
        await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
        await PruneAsync(connection, cancellationToken).ConfigureAwait(false);
        await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (DbCommand command = DatabaseCommands.Prepare(connection, transaction, provider, commands[LockAccount], [account]))
        {
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long id || id != account)
            {
                throw new InvalidDataException("The account is unavailable.");
            }
        }

        await PutLockedAsync(connection, transaction, session, false, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal Task<int> PruneAsync(DbConnection connection, CancellationToken cancellationToken) =>
        ExecuteAsync(connection, null, Prune, [time.GetUtcNow().ToUnixTimeMilliseconds()], 0, SessionTokens.MaxSessionsPerPerson, cancellationToken);

    internal async Task PutLockedAsync(DbConnection connection, DbTransaction transaction, SessionInfo session, bool paired,
        CancellationToken cancellationToken)
    {
        long account = Account(session.Person);
        byte[] fingerprint = Fingerprint(session.Fingerprint);
        Validate(session);
        long created = session.CreatedAt.ToUnixTimeMilliseconds();
        long idle = session.IdleTimeout.Ticks / TimeSpan.TicksPerMillisecond;
        long expires = session.AbsoluteExpiresAt.ToUnixTimeMilliseconds();
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        await ExecuteAsync(connection, transaction, Evict, [account, now], 0, 1, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, Put, [account, fingerprint, created, idle, expires, paired ? 1L : 0L],
            1, 1, cancellationToken).ConfigureAwait(false);
    }

    private void Validate(SessionInfo session)
    {
        long created = session.CreatedAt.ToUnixTimeMilliseconds();
        long idle = session.IdleTimeout.Ticks / TimeSpan.TicksPerMillisecond;
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        if (created < 0 || created > now || session.LastSeenAt != session.CreatedAt || idle <= 0
            || session.IdleExpiresAt - session.CreatedAt != session.IdleTimeout || session.IdleExpiresAt > session.AbsoluteExpiresAt
            || session.AbsoluteExpiresAt - session.CreatedAt > CookieAlphabet.MaxLifetime || created + idle <= now)
        {
            throw new InvalidDataException("Invalid new session.");
        }
    }

    public async Task<SessionInfo?> FindAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] lookup = Fingerprint(fingerprint);
        await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = DatabaseCommands.Prepare(connection, null, provider, commands[Find],
            [lookup, time.GetUtcNow().ToUnixTimeMilliseconds()]);
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        SessionInfo? result = null;
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result = await ReadAsync(reader, cancellationToken).ConfigureAwait(false);
            if (!lookup.AsSpan().SequenceEqual(result.Fingerprint) || await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("Unexpected session lookup result.");
            }
        }

        await FinishAsync(reader, cancellationToken).ConfigureAwait(false);
        return result?.IdleExpiresAt > time.GetUtcNow() ? result : null;
    }

    public async Task<bool> EndAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] lookup = Fingerprint(fingerprint);
        await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(connection, null, End, [lookup], 0, 1, cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<int> EndAllOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long account = Account(person);
        await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(connection, null, EndAll, [account], 0, SessionTokens.MaxSessionsPerPerson, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SessionInfo>> ListOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long account = Account(person);
        await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = DatabaseCommands.Prepare(connection, null, provider, commands[ListSessions],
            [account, time.GetUtcNow().ToUnixTimeMilliseconds()]);
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<SessionInfo> results = [];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            SessionInfo session = await ReadAsync(reader, cancellationToken).ConfigureAwait(false);
            if (results.Count >= SessionTokens.MaxSessionsPerPerson || session.Person != person)
            {
                throw new InvalidDataException("Unexpected session list.");
            }

            results.Add(session);
        }

        await FinishAsync(reader, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = time.GetUtcNow();
        results.RemoveAll(item => item.IdleExpiresAt <= now);
        return results;
    }

    private async Task<int> ExecuteAsync(DbConnection connection, DbTransaction? transaction, string key,
        object[] values, int minimum, int maximum, CancellationToken cancellationToken)
    {
        await using DbCommand command = DatabaseCommands.Prepare(connection, transaction, provider, commands[key], values);
        int changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return changed >= minimum && changed <= maximum ? changed : throw new InvalidDataException("Unexpected session change count.");
    }

    private static async Task FinishAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        if (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("Unexpected session results.");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<SessionInfo> ReadAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        if (reader.FieldCount != 7
            || await reader.GetFieldValueAsync<object>(0, cancellationToken).ConfigureAwait(false) is not byte[] { Length: SessionTokens.TokenBytes } fingerprint
            || await reader.GetFieldValueAsync<object>(1, cancellationToken).ConfigureAwait(false) is not long account
            || await reader.GetFieldValueAsync<object>(2, cancellationToken).ConfigureAwait(false) is not long created
            || await reader.GetFieldValueAsync<object>(3, cancellationToken).ConfigureAwait(false) is not long seen
            || await reader.GetFieldValueAsync<object>(4, cancellationToken).ConfigureAwait(false) is not long idle
            || await reader.GetFieldValueAsync<object>(5, cancellationToken).ConfigureAwait(false) is not long idleUntil
            || await reader.GetFieldValueAsync<object>(6, cancellationToken).ConfigureAwait(false) is not long expires
            || account <= 0 || created < 0 || seen < created || seen > time.GetUtcNow().ToUnixTimeMilliseconds()
            || expires <= seen || expires > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() || expires - created > LongestMs
            || idle <= 0 || idle > expires - created || idleUntil != Math.Min(seen + idle, expires))
        {
            throw new InvalidDataException("Invalid stored session.");
        }

        return new(fingerprint, account.ToString(CultureInfo.InvariantCulture), DateTimeOffset.FromUnixTimeMilliseconds(created),
            DateTimeOffset.FromUnixTimeMilliseconds(seen), TimeSpan.FromMilliseconds(idle),
            DateTimeOffset.FromUnixTimeMilliseconds(idleUntil), DateTimeOffset.FromUnixTimeMilliseconds(expires));
    }

    private static byte[] Fingerprint(ReadOnlyMemory<byte> value) =>
        value.Length == SessionTokens.TokenBytes ? value.ToArray() : throw new InvalidDataException("Invalid session fingerprint.");

    private static long Account(string person) =>
        long.TryParse(person, NumberStyles.None, CultureInfo.InvariantCulture, out long account)
            && account > 0 && account.ToString(CultureInfo.InvariantCulture) == person
            ? account : throw new InvalidDataException("Invalid session account.");
}
