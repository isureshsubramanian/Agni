namespace Agni.Web.Access;

internal sealed record PendingPhone(string SealedPhone, Guid CredentialVersion)
{
    public override string ToString() => nameof(PendingPhone);
}
