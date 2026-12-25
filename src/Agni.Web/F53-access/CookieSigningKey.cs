namespace Agni.Web.Access;

internal sealed record CookieSigningKey(string Id, DateTimeOffset Created, string SealedKey)
{
    public override string ToString() => nameof(CookieSigningKey);
}
