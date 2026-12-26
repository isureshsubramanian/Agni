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
        AccessResult result = await ProveAgainAsync(session, password, code, network, async (transaction, now, person, token) =>
        {
            await transaction.ReplaceRecoveryCodesAsync(person.Number, HashRecoveryCodes(codes), token).ConfigureAwait(false);
            change = new AccessChange(person.Name, AccessChangeKind.RecoveryCodesRenewed, now);
            return new AccessResult(AccessStatus.Accepted);
        }, cancellationToken).ConfigureAwait(false);
        if (result.Status != AccessStatus.Accepted)
            return new AccessRecoveryCodes(result.Status, [], result.RetryAfter);

        Report(change);
        return new AccessRecoveryCodes(AccessStatus.Accepted, codes);
    }

    public ValueTask<AccessResult> StartPhoneEnrollmentAsync(AccessSession session, string password, string? code,
        IPAddress? network, CancellationToken cancellationToken) =>
        ProveAgainAsync(session, password, code, network, async (transaction, now, person, token) =>
        {
            string secret = CreatePhoneSecret(person.Id, out string sealedPhone);
            await transaction.SetPendingPhoneAsync(session.Digest,
                new PendingPhone(sealedPhone, person.CredentialVersion, now + s_freshProof), token).ConfigureAwait(false);
            return new AccessResult(AccessStatus.Accepted, secret);
        }, cancellationToken);

    public async ValueTask<AccessStatus> ConfirmPhoneEnrollmentAsync(AccessSession session, string? code,
        CancellationToken cancellationToken)
    {
        AccessChange? change = await InStore(async (transaction, now, token) =>
        {
            if (await LockSessionAsync(transaction, session.Digest, token).ConfigureAwait(false) is not { } owner ||
                owner.Entry.Pending is not { } pending ||
                pending.CredentialVersion != owner.Person.CredentialVersion)
                return null;

            AccessAccount changed = owner.Person with { SealedPhone = pending.SealedPhone, LastPhoneStep = -1 };
            if (PhoneCodes.Match(_secrets, changed, code, now) is not { } step)
                return null;

            await transaction.SetPendingPhoneAsync(session.Digest, null, token).ConfigureAwait(false);
            await transaction.RemoveSessionsAsync(changed.Number, session.Digest, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(changed with
            {
                LastPhoneStep = step,
                ChallengeVersion = Guid.NewGuid()
            }, token).ConfigureAwait(false);
            return new AccessChange(changed.Name, AccessChangeKind.PhoneReplaced, now);
        }, cancellationToken).ConfigureAwait(false);
        return Report(change);
    }

    private async ValueTask<AccessResult> ProveAgainAsync(AccessSession session, string password, string? code, IPAddress? network,
        Func<IAccessTransaction, DateTimeOffset, AccessAccount, CancellationToken, ValueTask<AccessResult>> change,
        CancellationToken cancellationToken)
    {
        if (!AccessPasswords.Fits(password, minimum: 1))
            return new AccessResult(AccessStatus.InvalidInput);

        PasswordAttempt attempt = await ReserveForSessionAsync(session, network, secondProof: true, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Account: { } original, Keys: { } keys })
            return new AccessResult(attempt.Status, retryAfter: attempt.RetryAfter);

        var (entered, correct) = await PasswordWork.RunAsync(PasswordOwner.Person(original.Name),
            () => AccessPasswords.Verify(original.PasswordHash, password, out _), cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        if (!correct)
            return new AccessResult(AccessStatus.Rejected);

        return await InStore(async (transaction, now, token) =>
        {
            if (await LockSessionAsync(transaction, session.Digest, token).ConfigureAwait(false) is not { Person: var person } ||
                person.CredentialVersion != original.CredentialVersion)
                return new AccessResult(AccessStatus.Rejected);

            SecondProof proof = await CheckSecondProofAsync(transaction, now, person, code, token).ConfigureAwait(false);
            if (proof.Result.Status != AccessStatus.Accepted)
                return proof.Result;

            await keys.ClearAsync(transaction, token).ConfigureAwait(false);
            return await change(transaction, now, proof.Person, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private ValueTask<PasswordAttempt> ReserveForSessionAsync(AccessSession session, IPAddress? network, bool secondProof,
        CancellationToken cancellationToken) =>
        InStore(async (transaction, now, token) =>
        {
            if (await transaction.FindSessionAsync(session.Digest, forUpdate: false, token).ConfigureAwait(false) is not { } entry ||
                await transaction.FindPersonAsync(entry.Person, forUpdate: false, token).ConfigureAwait(false) is not { } person)
                return new PasswordAttempt(AccessStatus.Rejected);

            if (secondProof && (now - entry.Started).Duration() > s_freshProof)
                return new PasswordAttempt(AccessStatus.ProofRequired);

            var keys = PasswordAttemptKeys.For(person.Name, person.CredentialVersion, network).OfSession(session.Digest);
            TimeSpan wait = secondProof
                ? await AttemptLimit.PerFactor.WaitAsync(transaction, FactorKey(person.Name), now, token).ConfigureAwait(false)
                : TimeSpan.Zero;
            if (wait == TimeSpan.Zero)
                wait = (await keys.ReserveAsync(transaction, now, solved: null, token).ConfigureAwait(false)).Wait;

            return wait > TimeSpan.Zero
                ? new PasswordAttempt(AccessStatus.SlowDown, RetryAfter: wait)
                : new PasswordAttempt(AccessStatus.Accepted, person, keys);
        }, cancellationToken);

    private async ValueTask<SecondProof> CheckSecondProofAsync(IAccessTransaction transaction, DateTimeOffset now,
        AccessAccount person, string? code, CancellationToken cancellationToken)
    {
        string attemptKey = FactorKey(person.Name);
        TimeSpan wait = await AttemptLimit.PerFactor.WaitAsync(transaction, attemptKey, now, cancellationToken).ConfigureAwait(false);
        if (wait > TimeSpan.Zero)
            return new SecondProof(new AccessResult(AccessStatus.SlowDown, retryAfter: wait), person);

        long? phoneStep = PhoneCodes.Match(_secrets, person, code, now);
        string? recovery = phoneStep is null ? AccessTokens.Digest(code) : null;
        bool recovered = recovery is not null &&
            await transaction.RemoveRecoveryCodeAsync(person.Number, recovery, cancellationToken).ConfigureAwait(false);
        if (phoneStep is null && !recovered)
        {
            await AttemptLimit.PerFactor.CountAsync(transaction, attemptKey, now, cancellationToken).ConfigureAwait(false);
            return new SecondProof(new AccessResult(AccessStatus.Rejected), person);
        }

        await transaction.RemoveCounterAsync(attemptKey, cancellationToken).ConfigureAwait(false);
        AccessAccount proven = person with { LastPhoneStep = phoneStep ?? person.LastPhoneStep };
        if (phoneStep is not null)
            await transaction.UpdatePersonAsync(proven, cancellationToken).ConfigureAwait(false);

        return new SecondProof(new AccessResult(AccessStatus.Accepted), proven);
    }

    private static async ValueTask<SessionOwner?> LockSessionAsync(IAccessTransaction transaction, string digest,
        CancellationToken cancellationToken)
    {
        if (await transaction.FindSessionAsync(digest, forUpdate: false, cancellationToken).ConfigureAwait(false) is not { } first ||
            await transaction.FindPersonAsync(first.Person, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } person ||
            await transaction.FindSessionAsync(digest, forUpdate: true, cancellationToken).ConfigureAwait(false) is not { } entry ||
            entry.Person != person.Number)
            return null;

        return new SessionOwner(entry, person);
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

    private static string[] HashRecoveryCodes(ImmutableArray<string> codes) =>
        [.. codes.Select(code => AccessTokens.Digest(code)!)];
}
