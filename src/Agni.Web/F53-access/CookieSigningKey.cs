namespace Agni.Web.Access;

internal sealed record CookieSigningKey(DateTimeOffset Created, string SealedKey)
{
    public override string ToString() => nameof(CookieSigningKey);
}
