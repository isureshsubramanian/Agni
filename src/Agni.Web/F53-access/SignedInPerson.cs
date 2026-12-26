namespace Agni.Web.Access;

public sealed class SignedInPerson
{
    internal SignedInPerson(AccessSession session, string account, IReadOnlyList<string> roles, DateTimeOffset started)
    {
        Session = session;
        Account = account;
        Roles = roles;
        Started = started;
    }

    public AccessSession Session { get; }

    public string Account { get; }

    public IReadOnlyList<string> Roles { get; }

    public DateTimeOffset Started { get; }
}
