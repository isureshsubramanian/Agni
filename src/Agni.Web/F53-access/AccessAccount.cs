namespace Agni.Web.Access;

internal sealed record AccessAccount(
    long Number,
    Guid Id,
    string Name,
    string PasswordHash,
    string SealedPhone,
    long LastPhoneStep,
    Guid CredentialVersion,
    Guid ChallengeVersion)
{
    public override string ToString() => nameof(AccessAccount);
}
