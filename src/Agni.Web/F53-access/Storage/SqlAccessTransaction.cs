using System.Data.Common;

namespace Agni.Web.Access;

internal sealed partial class SqlAccessTransaction(
    AccessDialect dialect, DbConnection connection, DbTransaction transaction, DateTimeOffset now, SessionWatches watches)
    : IAccessTransaction
{
    private const string PersonColumns =
        "p.person_number, p.person_id, p.account_name, p.password_hash, p.sealed_phone, p.last_phone_step, p.credential_version, p.challenge_version";

    private readonly List<string> _endedSessions = [];
    private readonly Dictionary<string, LockedCounter> _counters = new(StringComparer.Ordinal);

    internal IReadOnlyList<string> EndedSessions => _endedSessions;

    public async ValueTask<AccessAccount?> FindPersonAsync(string name, bool forUpdate, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {PersonColumns} FROM {dialect.Table("agni_people", "p", forUpdate)} " +
            $"WHERE p.account_name = {command.Text(name)}{dialect.Lock("p", forUpdate)}";
        return Single(await QueryAsync(command, text, ReadPerson, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<AccessAccount?> FindPersonAsync(long number, bool forUpdate, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {PersonColumns} FROM {dialect.Table("agni_people", "p", forUpdate)} " +
            $"WHERE p.person_number = {command.Number(number)}{dialect.Lock("p", forUpdate)}";
        return Single(await QueryAsync(command, text, ReadPerson, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<long> AddPersonAsync(AccessAccount person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_people (person_id, account_name, password_hash, sealed_phone, last_phone_step, " +
            $"credential_version, challenge_version, created_at){dialect.Output("INSERTED", "person_number")} VALUES (" +
            $"{command.Version(person.Id)}, {command.Text(person.Name)}, {command.Text(person.PasswordHash)}, " +
            $"{command.Text(person.SealedPhone)}, {command.Number(person.LastPhoneStep)}, {command.Version(person.CredentialVersion)}, " +
            $"{command.Version(person.ChallengeVersion)}, {command.Time(now)}){dialect.Returning("person_number")}";
        List<long> numbers = await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return numbers.Count == 1 ? numbers[0] : throw new AccessStorageException("The database did not return the new person's number.");
    }

    public async ValueTask UpdatePersonAsync(AccessAccount person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"UPDATE agni_people SET password_hash = {command.Text(person.PasswordHash)}, " +
            $"sealed_phone = {command.Text(person.SealedPhone)}, last_phone_step = {command.Number(person.LastPhoneStep)}, " +
            $"credential_version = {command.Version(person.CredentialVersion)}, challenge_version = {command.Version(person.ChallengeVersion)} " +
            $"WHERE person_number = {command.Number(person.Number)} AND person_id = {command.Version(person.Id)}";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ReplaceRecoveryCodesAsync(long person, IReadOnlyCollection<string> digests, CancellationToken cancellationToken)
    {
        var removal = Command();
        await ChangeAsync(removal, $"DELETE FROM agni_recovery_codes WHERE person_number = {removal.Number(person)}", cancellationToken)
            .ConfigureAwait(false);
        if (digests.Count == 0)
            return;

        var insert = Command();
        string rows = string.Join(", ", digests.Distinct(StringComparer.Ordinal)
            .Select(digest => $"({insert.Number(person)}, {insert.Text(digest)})"));
        await ChangeAsync(insert, $"INSERT INTO agni_recovery_codes (person_number, code_hash) VALUES {rows}", cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<bool> HasRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT r.code_hash FROM agni_recovery_codes r WHERE r.person_number = {command.Number(person)} " +
            $"AND r.code_hash = {command.Text(digest)}";
        return (await QueryAsync(command, text, reader => AccessColumns.Text(reader, 0), cancellationToken).ConfigureAwait(false)).Count > 0;
    }

    public async ValueTask<bool> RemoveRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"DELETE FROM agni_recovery_codes WHERE person_number = {command.Number(person)} AND code_hash = {command.Text(digest)}";
        return await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false) > 0;
    }

    private static AccessAccount ReadPerson(DbDataReader reader) => new(
        AccessColumns.Number(reader, 0), AccessColumns.Version(reader, 1), AccessColumns.Text(reader, 2), AccessColumns.Text(reader, 3),
        AccessColumns.Text(reader, 4), AccessColumns.Number(reader, 5), AccessColumns.Version(reader, 6), AccessColumns.Version(reader, 7));

    private AccessCommand Command() => new(dialect);

    private static T? Single<T>(List<T> rows) where T : class => rows.Count == 1 ? rows[0] : null;

    private ValueTask<List<T>> QueryAsync<T>(AccessCommand command, string text, Func<DbDataReader, T> read,
        CancellationToken cancellationToken) =>
        AccessQueries.ReadAsync(command, connection, transaction, text, read, cancellationToken);

    private ValueTask<int> ChangeAsync(AccessCommand command, string text, CancellationToken cancellationToken) =>
        AccessQueries.ChangeAsync(command, connection, transaction, text, cancellationToken);
}
