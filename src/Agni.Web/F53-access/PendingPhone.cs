namespace Agni.Web.Access;

internal sealed record PendingPhone(string SealedPhone, Guid CredentialVersion, DateTimeOffset Until)
{
    public override string ToString() => nameof(PendingPhone);
}
