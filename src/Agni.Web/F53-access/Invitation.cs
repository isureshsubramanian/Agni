namespace Agni.Web.Access;

public sealed class Invitation
{
    internal Invitation(string? code, bool known)
    {
        Code = code;
        Known = known;
    }

    public string? Code { get; }

    public bool Known { get; }

    public override string ToString() => nameof(Invitation);
}
