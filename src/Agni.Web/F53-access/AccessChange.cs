namespace Agni.Web.Access;

public sealed class AccessChange
{
    internal AccessChange(string account, AccessChangeKind kind, DateTimeOffset at)
    {
        Account = account;
        Kind = kind;
        At = at;
    }

    public string Account { get; }

    public AccessChangeKind Kind { get; }

    public DateTimeOffset At { get; }

    public string? KeyName { get; init; }

    public DateTimeOffset? KeyEnds { get; init; }
}
