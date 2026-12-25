using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private const int RecoveryCodeCount = 10;
    private static readonly TimeSpan s_freshProof = TimeSpan.FromMinutes(5);

    public async ValueTask<AccessRecoveryCodes> RenewRecoveryCodesAsync(AccessSession session, string password, string? code,
        IPAddress? network, CancellationToken cancellationToken)
    {
        ImmutableArray<string> codes = CreateRecoveryCodes();
        AccessChange? change = null;
        AccessResult result = await ProveAgainAsync(session, password, code, network, (transaction, now, account, person) =>
        {
            transaction.Write(account, person with { RecoveryHashes = HashRecoveryCodes(codes) });
            change = new AccessChange(account, AccessChangeKind.RecoveryCodesRenewed, now);
            return new AccessResult(AccessStatus.Accepted);
        }, cancellationToken).ConfigureAwait(false);
        if (result.Status != AccessStatus.Accepted)
            return new AccessRecoveryCodes(result.Status, [], result.RetryAfter);

        Report(change);
        return new AccessRecoveryCodes(AccessStatus.Accepted, codes);
    }

    public ValueTask<AccessResult> StartPhoneEnrollmentAsync(AccessSession session, string password, string? code,
        IPAddress? network, CancellationToken cancellationToken) =>
        ProveAgainAsync(session, password, code, network, (transaction, now, account, person) =>
        {
            string secret = CreatePhoneSecret(person.Id, out string sealedPhone);
            transaction.Write(account, person);
            transaction.Write(session.Digest, new PendingPhone(sealedPhone, person.CredentialVersion), now + s_freshProof);
            return new AccessResult(AccessStatus.Accepted, secret);
        }, cancellationToken);

    public async ValueTask<AccessStatus> ConfirmPhoneEnrollmentAsync(AccessSession session, string? code,
        CancellationToken cancellationToken)
    {
        AccessChange? change = await InStore((transaction, now) =>
        {
            if (transaction.Read<SessionEntry>(session.Digest) is not { } entry ||
                transaction.Read<AccessAccount>(entry.Account) is not { } person ||
                transaction.Read<PendingPhone>(session.Digest) is not { } pending ||
                pending.CredentialVersion != person.CredentialVersion)
                return null;

            AccessAccount changed = person with { SealedPhone = pending.SealedPhone, LastPhoneStep = -1 };
            if (PhoneCodes.Match(_secrets, changed, code, now) is not { } step)
                return null;

            transaction.Remove<PendingPhone>(session.Digest);
            transaction.Write(entry.Account, RevokeSessions(transaction, changed, session.Digest) with
            {
                LastPhoneStep = step,
                ChallengeVersion = Guid.NewGuid()
            });
            return new AccessChange(entry.Account, AccessChangeKind.PhoneReplaced, now);
        }, cancellationToken).ConfigureAwait(false);
        return Report(change);
    }

    private async ValueTask<AccessResult> ProveAgainAsync(AccessSession session, string password, string? code, IPAddress? network,
        Func<IAccessTransaction, DateTimeOffset, string, AccessAccount, AccessResult> change, CancellationToken cancellationToken)
    {
        if (!AccessPasswords.Fits(password, minimum: 1))
            return new AccessResult(AccessStatus.InvalidInput);

        PasswordAttempt attempt = await ReserveForSessionAsync(session, network, secondProof: true, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Account: { } original, Keys: { } keys })
            return new AccessResult(attempt.Status, retryAfter: attempt.RetryAfter);

        var (entered, correct) = await PasswordWork.RunAsync(
            () => AccessPasswords.Verify(original.PasswordHash, password, out _), cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        if (!correct)
            return new AccessResult(AccessStatus.Rejected);

        return await InStore((transaction, now) =>
        {
            if (transaction.Read<SessionEntry>(session.Digest) is not { } entry ||
                transaction.Read<AccessAccount>(entry.Account) is not { } person ||
                person.CredentialVersion != original.CredentialVersion)
                return new AccessResult(AccessStatus.Rejected);

            AccessResult proof = CheckSecondProof(transaction, now, entry.Account, person, code, out AccessAccount proven);
            if (proof.Status != AccessStatus.Accepted)
                return proof;

            keys.Clear(transaction);
            return change(transaction, now, entry.Account, proven);
        }, cancellationToken).ConfigureAwait(false);
    }

    private ValueTask<PasswordAttempt> ReserveForSessionAsync(AccessSession session, IPAddress? network, bool secondProof,
        CancellationToken cancellationToken) =>
        InStore((transaction, now) =>
        {
            if (transaction.Read<SessionEntry>(session.Digest) is not { } entry ||
                transaction.Read<AccessAccount>(entry.Account) is not { } person)
                return new PasswordAttempt(AccessStatus.Rejected);

            if (secondProof && (now - entry.Started).Duration() > s_freshProof)
                return new PasswordAttempt(AccessStatus.ProofRequired);

            var keys = PasswordAttemptKeys.For(entry.Account, person.CredentialVersion, network);
            TimeSpan wait = secondProof
                ? AttemptLimit.PerFactor.Wait(transaction, FactorKey(entry.Account), now)
                : TimeSpan.Zero;
            if (wait == TimeSpan.Zero)
                wait = keys.Reserve(transaction, now);

            return wait > TimeSpan.Zero
                ? new PasswordAttempt(AccessStatus.SlowDown, RetryAfter: wait)
                : new PasswordAttempt(AccessStatus.Accepted, person, keys);
        }, cancellationToken);

    private AccessResult CheckSecondProof(IAccessTransaction transaction, DateTimeOffset now, string account,
        AccessAccount person, string? code, out AccessAccount proven)
    {
        proven = person;
        string attemptKey = FactorKey(account);
        TimeSpan wait = AttemptLimit.PerFactor.Wait(transaction, attemptKey, now);
        if (wait > TimeSpan.Zero)
            return new AccessResult(AccessStatus.SlowDown, retryAfter: wait);

        long? phoneStep = PhoneCodes.Match(_secrets, person, code, now);
        string? recovery = AccessTokens.Digest(code);
        if (phoneStep is null && (recovery is null || !person.RecoveryHashes.Contains(recovery)))
        {
            AttemptLimit.PerFactor.Count(transaction, attemptKey, now);
            return new AccessResult(AccessStatus.Rejected);
        }

        transaction.Remove<AttemptWindow>(attemptKey);
        proven = person with
        {
            LastPhoneStep = phoneStep ?? person.LastPhoneStep,
            RecoveryHashes = recovery is null ? person.RecoveryHashes : person.RecoveryHashes.Remove(recovery)
        };
        return new AccessResult(AccessStatus.Accepted);
    }

    private static string FactorKey(string account) => "factor:" + AccessTokens.DigestText(account);

    private string CreatePhoneSecret(Guid accountId, out string sealedPhone)
    {
        byte[] secret = RandomNumberGenerator.GetBytes(PhoneCodes.SecretSize);
        try
        {
            sealedPhone = _secrets.Encrypt(secret, PhoneCodes.Purpose(accountId));
            return Convert.ToHexString(secret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static ImmutableArray<string> CreateRecoveryCodes() =>
        [.. Enumerable.Range(0, RecoveryCodeCount).Select(_ => AccessTokens.Create())];

    private static ImmutableHashSet<string> HashRecoveryCodes(ImmutableArray<string> codes) =>
        codes.Select(code => AccessTokens.Digest(code)!).ToImmutableHashSet();
}
