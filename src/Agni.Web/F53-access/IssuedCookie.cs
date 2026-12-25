namespace Agni.Web.Access;

internal sealed record IssuedCookie(string Value, string Digest)
{
    public override string ToString() => nameof(IssuedCookie);
}
