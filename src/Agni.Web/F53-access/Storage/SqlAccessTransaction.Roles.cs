namespace Agni.Web.Access;

internal sealed partial class SqlAccessTransaction
{
    public async ValueTask<IReadOnlyList<string>> ReadRolesAsync(long person, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT r.role_name FROM agni_person_roles r WHERE r.person_number = {command.Number(person)} " +
            "AND r.customer_number IS NULL ORDER BY r.role_name";
        return await QueryAsync(command, text, reader => AccessColumns.Text(reader, 0), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> AddRoleAsync(long person, string role, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if ((await ReadRolesAsync(person, cancellationToken).ConfigureAwait(false)).Contains(role, StringComparer.Ordinal))
        {
            return false;
        }

        var command = Command();
        string text = "INSERT INTO agni_person_roles (person_number, role_name, customer_number, assigned_at) VALUES (" +
            $"{command.Number(person)}, {command.Text(role)}, NULL, {command.Time(at)})";
        return await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask<bool> RemoveRoleAsync(long person, string role, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"DELETE FROM agni_person_roles WHERE person_number = {command.Number(person)} " +
            $"AND role_name = {command.Text(role)} AND customer_number IS NULL";
        return await ChangeAsync(command, text, cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask<IReadOnlyList<long>> RoleHoldersAsync(string role, CancellationToken cancellationToken)
    {
        var command = Command();
        string text = $"SELECT r.person_number FROM agni_person_roles r WHERE r.role_name = {command.Text(role)} " +
            "AND r.customer_number IS NULL ORDER BY r.person_number";
        return await QueryAsync(command, text, reader => AccessColumns.Number(reader, 0), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<AccessAccount>> ListPeopleAsync(long after, int count, CancellationToken cancellationToken)
    {
        var command = Command();
        string most = command.Number(count);
        string text = $"SELECT {dialect.First(most)}{PersonColumns} FROM agni_people p WHERE p.person_number > {command.Number(after)} " +
            $"ORDER BY p.person_number{dialect.Limit(most)}";
        return await QueryAsync(command, text, ReadPerson, cancellationToken).ConfigureAwait(false);
    }
}
