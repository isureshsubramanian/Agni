using System.Collections.Immutable;

namespace Agni.Web.Access;

internal sealed record AccessAccount(
    Guid Id,
    string PasswordHash,
    string SealedPhone,
    long LastPhoneStep,
    Guid CredentialVersion,
    Guid ChallengeVersion,
    ImmutableHashSet<string> RecoveryHashes,
    ImmutableHashSet<string> Sessions)
{
    public override string ToString() => nameof(AccessAccount);
}
