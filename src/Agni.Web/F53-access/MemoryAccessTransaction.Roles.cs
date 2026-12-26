namespace Agni.Web.Access;

internal sealed partial class MemoryAccessTransaction
{
    public ValueTask<IReadOnlyList<string>> ReadRolesAsync(long person, CancellationToken cancellationToken) =>
        Done<IReadOnlyList<string>>([.. State.Roles.Where(held => held.Person == person).Select(static held => held.Role).Order(StringComparer.Ordinal)],
            cancellationToken);

    public ValueTask<bool> AddRoleAsync(long person, string role, DateTimeOffset at, CancellationToken cancellationToken)
    {
        RequirePerson(person);
        bool added = !State.Roles.Contains((person, role));
        State = State with { Roles = State.Roles.Add((person, role)) };
        return Done(added, cancellationToken);
    }

    public ValueTask<bool> RemoveRoleAsync(long person, string role, CancellationToken cancellationToken)
    {
        bool present = State.Roles.Contains((person, role));
        State = State with { Roles = State.Roles.Remove((person, role)) };
        return Done(present, cancellationToken);
    }

    public ValueTask<IReadOnlyList<long>> RoleHoldersAsync(string role, CancellationToken cancellationToken) =>
        Done<IReadOnlyList<long>>([.. State.Roles.Where(held => held.Role == role).Select(static held => held.Person).Order()], cancellationToken);

    public ValueTask<IReadOnlyList<AccessAccount>> ListPeopleAsync(long after, int count, CancellationToken cancellationToken) =>
        Done<IReadOnlyList<AccessAccount>>([.. State.People.Values.Where(person => person.Number > after).OrderBy(static person => person.Number).Take(count)],
            cancellationToken);
}
