using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private const int CodeRounds = 3;

    private delegate ValueTask<CodeHolder?> CodeReader(IAccessTransaction transaction, string digest, bool forUpdate, CancellationToken cancellationToken);

    public async ValueTask<AccountEnrollment?> AcceptInvitationAsync(string code, string password, string manager, CancellationToken cancellationToken) =>
        GoodPassword(password)
            ? await UseCodeAsync(code, password, manager, ReadInvitationAsync, cancellationToken).ConfigureAwait(false)
            : null;

    public async ValueTask<AccountEnrollment?> FinishPhoneRestartAsync(string code, string password, CancellationToken cancellationToken) =>
        AccessPasswords.Fits(password, minimum: 1)
            ? await UseCodeAsync(code, password, manager: null, ReadPhoneRestartAsync, cancellationToken).ConfigureAwait(false)
            : null;

    private async ValueTask<AccountEnrollment?> UseCodeAsync(string code, string password, string? manager, CodeReader read, CancellationToken cancellationToken)
    {
        if (AccessTokens.Digest(code) is not { } digest)
        {
            return null;
        }

        string attempts = "code:" + digest;
        var (wait, holder) = await InStore<(TimeSpan, CodeHolder?)>(async (transaction, now, token) =>
        {
            TimeSpan blocked = await AttemptLimit.PerFactor.WaitAsync(transaction, attempts, now, token).ConfigureAwait(false);
            if (blocked > TimeSpan.Zero)
            {
                return (blocked, null);
            }

            await AttemptLimit.PerFactor.CountAsync(transaction, attempts, now, token).ConfigureAwait(false);
            return (TimeSpan.Zero, await read(transaction, digest, false, token).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
        if (wait > TimeSpan.Zero)
        {
            throw AccountRefusals.Of(new AccessResult(AccessStatus.SlowDown, retryAfter: wait), AccountRefusals.CodeRefused);
        }

        ImmutableArray<string> recovery = CreateRecoveryCodes();
        for (int round = 0; round < CodeRounds && holder is not null; round++)
        {
            CodeHolder seen = holder;
            var (entered, hash) = await PasswordWork.RunAsync(PasswordOwner.Person(digest), () => seen.HasPassword
                ? AccessPasswords.Verify(seen.Person.PasswordHash, password, out _) ? seen.Person.PasswordHash : null
                : AccessPasswords.Hash(password), cancellationToken).ConfigureAwait(false);
            if (!entered)
            {
                throw AccountRefusals.Of(Busy(), AccountRefusals.CodeRefused);
            }

            if (hash is null)
            {
                return null;
            }

            AccessChange? change = null;
            (holder, AccountEnrollment? made) = await InStore<(CodeHolder?, AccountEnrollment?)>(async (transaction, now, token) =>
            {
                change = null;
                await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
                if (await read(transaction, digest, true, token).ConfigureAwait(false) is not { } current)
                {
                    return (null, null);
                }

                if (current.HasPassword != seen.HasPassword || (current.HasPassword && current.Person.PasswordHash != hash))
                {
                    return (current, null);
                }

                if (current.Use == CodeUse.FirstManager && !await TakeFirstPlaceAsync(transaction, current.Person.Number, manager!, now, token).ConfigureAwait(false))
                {
                    return (null, null);
                }

                if (current.Use == CodeUse.Phone)
                {
                    await transaction.UseResetCodeAsync(digest, token).ConfigureAwait(false);
                    change = new AccessChange(current.Person.Name, AccessChangeKind.PhoneReplaced, now);
                }
                else
                {
                    await transaction.AddRoleAsync(current.Person.Number, AccessMarks.Joining, now, token).ConfigureAwait(false);
                }

                AccountEnrollment enrollment = await GiveProofsAsync(transaction, current.Person with
                {
                    PasswordHash = hash,
                    CredentialVersion = current.Use == CodeUse.Phone ? Guid.NewGuid() : JoinedVersion(digest)
                }, recovery, token).ConfigureAwait(false);
                await transaction.RemoveCounterAsync(attempts, token).ConfigureAwait(false);
                return (current, enrollment);
            }, cancellationToken).ConfigureAwait(false);
            if (made is not null)
            {
                if (change is not null)
                {
                    Report(change);
                }

                return made;
            }
        }

        return null;
    }

    private async ValueTask<AccountEnrollment> GiveProofsAsync(IAccessTransaction transaction, AccessAccount person, ImmutableArray<string> recovery,
        CancellationToken cancellationToken)
    {
        string secret = CreatePhoneSecret(person.Id, out string sealedPhone);
        await transaction.UpdatePersonAsync(person with
        {
            SealedPhone = sealedPhone,
            LastPhoneStep = -1,
            ChallengeVersion = Guid.NewGuid()
        }, cancellationToken).ConfigureAwait(false);
        await transaction.ReplaceRecoveryCodesAsync(person.Number, HashRecoveryCodes(recovery), cancellationToken).ConfigureAwait(false);
        await transaction.RemoveCounterAsync(FactorKey(person.Name), cancellationToken).ConfigureAwait(false);
        return new AccountEnrollment(person.Id, person.Number, secret, recovery);
    }

    private static async ValueTask<CodeHolder?> ReadInvitationAsync(IAccessTransaction transaction, string digest, bool forUpdate, CancellationToken cancellationToken)
    {
        if (await transaction.FindResetCodeAsync(digest, forUpdate, cancellationToken).ConfigureAwait(false) is not { } invitation ||
            await transaction.FindPersonAsync(invitation.Person, forUpdate, cancellationToken).ConfigureAwait(false) is not { } person)
        {
            return null;
        }

        IReadOnlyList<string> roles = await transaction.ReadRolesAsync(person.Number, cancellationToken).ConfigureAwait(false);
        bool joining = roles.Contains(AccessMarks.Joining, StringComparer.Ordinal);
        if (roles.Contains(AccessMarks.Closed, StringComparer.Ordinal) || (!joining && person.PasswordHash != AccessMarks.Invited))
        {
            return null;
        }

        if (joining && person.CredentialVersion == JoinedVersion(digest))
        {
            return new CodeHolder(person, CodeUse.InvitationAgain);
        }

        return invitation.CredentialVersion == FirstManagerVersion(person) ? new CodeHolder(person, CodeUse.FirstManager)
            : invitation.CredentialVersion == person.CredentialVersion ? new CodeHolder(person, CodeUse.Invitation)
            : null;
    }

    private static async ValueTask<CodeHolder?> ReadPhoneRestartAsync(IAccessTransaction transaction, string digest, bool forUpdate, CancellationToken cancellationToken) =>
        await transaction.FindResetCodeAsync(digest, forUpdate, cancellationToken).ConfigureAwait(false) is { } restart &&
        await transaction.FindPersonAsync(restart.Person, forUpdate, cancellationToken).ConfigureAwait(false) is { } person &&
        restart.CredentialVersion == PhoneRestartVersion(person.CredentialVersion) &&
        person.PasswordHash != AccessMarks.Invited &&
        !await AccessMarks.IsClosedAsync(transaction, person.Number, cancellationToken).ConfigureAwait(false)
            ? new CodeHolder(person, CodeUse.Phone)
            : null;

    private static async ValueTask<bool> TakeFirstPlaceAsync(IAccessTransaction transaction, long person, string manager, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await IsPlaceTakenAsync(transaction, manager, person, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        foreach (long other in await transaction.RoleHoldersAsync(manager, cancellationToken).ConfigureAwait(false))
        {
            if (await AccessMarks.HasAsync(transaction, other, AccessMarks.Joining, cancellationToken).ConfigureAwait(false))
            {
                await transaction.RemoveRoleAsync(other, manager, cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.AddRoleAsync(person, manager, now, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async ValueTask<bool> IsPlaceTakenAsync(IAccessTransaction transaction, string manager, long? except, CancellationToken cancellationToken)
    {
        foreach (long number in await transaction.RoleHoldersAsync(manager, cancellationToken).ConfigureAwait(false))
        {
            if (number == except || await transaction.FindPersonAsync(number, forUpdate: false, cancellationToken).ConfigureAwait(false) is not { } person ||
                person.PasswordHash == AccessMarks.Invited)
            {
                continue;
            }

            IReadOnlyList<string> roles = await transaction.ReadRolesAsync(number, cancellationToken).ConfigureAwait(false);
            if (!roles.Contains(AccessMarks.Closed, StringComparer.Ordinal) && (!roles.Contains(AccessMarks.Joining, StringComparer.Ordinal) ||
                await transaction.HasLiveResetCodeAsync(number, cancellationToken).ConfigureAwait(false)))
            {
                return true;
            }
        }

        return false;
    }

    private static Guid FirstManagerVersion(AccessAccount person) => VersionOf("first manager " + person.CredentialVersion.ToString("N"));

    private static Guid JoinedVersion(string digest) => VersionOf("joined " + digest);

    private static Guid PhoneRestartVersion(Guid credentialVersion) => VersionOf("phone restart " + credentialVersion.ToString("N"));

    private static Guid VersionOf(string text) => Guid.ParseExact(AccessTokens.DigestText(text)[..32], "N");
}
