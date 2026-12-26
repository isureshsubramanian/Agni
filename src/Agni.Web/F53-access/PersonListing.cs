namespace Agni.Web.Access;

public sealed class PersonListing
{
    internal PersonListing(long number, string account, bool invited, bool closed, IReadOnlyList<string> roles)
    {
        Number = number;
        Account = account;
        Invited = invited;
        Closed = closed;
        Roles = roles;
    }

    public long Number { get; }

    public string Account { get; }

    public bool Invited { get; }

    public bool Closed { get; }

    public IReadOnlyList<string> Roles { get; }
}
