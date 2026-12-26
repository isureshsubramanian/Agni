using System.Data.Common;

namespace Agni.Web.Access;

internal sealed partial class SqlAccessTransaction
{
    private const string KeyColumns = "k.key_id, k.person_number, k.key_name, k.created_at, k.expires_at, r.right_name";

    private const string KeyRights = "INNER JOIN agni_program_key_rights r ON r.key_hash = k.key_hash";

    public async ValueTask AddProgramKeyAsync(string digest, ProgramKeyEntry key, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = "INSERT INTO agni_program_keys (key_hash, key_id, person_number, key_name, created_at, expires_at, revoked_at) VALUES (" +
            $"{command.Text(digest)}, {command.Version(key.Id)}, {command.Number(key.Person)}, {command.Text(key.Name)}, " +
            $"{command.Time(key.Created)}, {command.Time(key.Expires)}, NULL)";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
        var rights = Command();
        string rows = string.Join(", ", key.Rights.Select(right => $"({rights.Text(digest)}, {rights.Text(right)})"));
        await ChangeAsync(rights, $"INSERT INTO agni_program_key_rights (key_hash, right_name) VALUES {rows}", cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ProgramKeyEntry?> FindProgramKeyAsync(string digest, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {KeyColumns} FROM agni_program_keys k {KeyRights} WHERE k.key_hash = {command.Text(digest)} " +
            $"AND k.revoked_at IS NULL AND k.expires_at > {command.Time(now)} AND NOT EXISTS (SELECT c.person_number FROM agni_person_roles c " +
            $"WHERE c.person_number = k.person_number AND c.role_name = {command.Text(AccessMarks.Closed)}) ORDER BY r.right_name";
        return Single(Keys(await QueryAsync(command, text, ReadKey, cancellationToken).ConfigureAwait(false)));
    }

    public async ValueTask<ProgramKeyEntry?> FindProgramKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT {KeyColumns} FROM agni_program_keys k {KeyRights} WHERE k.key_id = {command.Version(id)} " +
            $"AND k.revoked_at IS NULL AND k.expires_at > {command.Time(now)} ORDER BY r.right_name";
        return Single(Keys(await QueryAsync(command, text, ReadKey, cancellationToken).ConfigureAwait(false)));
    }

    public async ValueTask<int> CountProgramKeysAsync(long person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT COUNT(*) FROM agni_program_keys k WHERE k.person_number = {command.Number(person)} " +
            $"AND k.revoked_at IS NULL AND k.expires_at > {command.Time(now)}";
        List<long> counts = await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
        return counts.Count > 0 ? (int)counts[0] : 0;
    }

    public async ValueTask<IReadOnlyList<ProgramKeyEntry>> ListProgramKeysAsync(string after, int count, CancellationToken cancellationToken)
    {
        var command = Command();
        string most = command.Number(count);
        string text = $"SELECT {KeyColumns} FROM (SELECT {dialect.First(most)}x.key_hash, x.key_id, x.person_number, x.key_name, x.created_at, x.expires_at " +
            $"FROM agni_program_keys x WHERE x.key_id > {command.Text(after)} AND x.revoked_at IS NULL AND x.expires_at > {command.Time(now)} " +
            $"ORDER BY x.key_id{dialect.Limit(most)}) k {KeyRights} ORDER BY k.key_id, r.right_name";
        return Keys(await QueryAsync(command, text, ReadKey, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<bool> CancelProgramKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        var command = Command();
        string moment = command.Time(now);
        string text = $"UPDATE agni_program_keys SET revoked_at = {moment} WHERE key_id = {command.Version(id)} AND revoked_at IS NULL AND expires_at > {moment}";
        return await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask CancelProgramKeysAsync(long person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"UPDATE agni_program_keys SET revoked_at = {command.Time(now)} WHERE person_number = {command.Number(person)} AND revoked_at IS NULL";
        await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false);
    }

    private static List<ProgramKeyEntry> Keys(List<(ProgramKeyEntry Key, string Right)> rows) =>
        [.. rows.GroupBy(static row => row.Key.Id).Select(static group => group.First().Key with { Rights = [.. group.Select(static row => row.Right)] })];

    private static (ProgramKeyEntry Key, string Right) ReadKey(DbDataReader reader) => (new ProgramKeyEntry(
        AccessColumns.Version(reader, 0), AccessColumns.Number(reader, 1), AccessColumns.Text(reader, 2), AccessColumns.Time(reader, 3),
        AccessColumns.Time(reader, 4), []), AccessColumns.Text(reader, 5));
}
