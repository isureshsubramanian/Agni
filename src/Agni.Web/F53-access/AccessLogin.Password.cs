using System.Net;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    public async ValueTask<AccessResult> CheckPasswordAsync(
        string account, string password, IPAddress? network, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null || !AccessPasswords.Fits(password, minimum: 1))
            return new(AccessStatus.InvalidInput);

        PasswordAttempt attempt = await InStore((transaction, now) =>
        {
            AccessAccount? person = transaction.Read<AccessAccount>(name);
            var keys = PasswordAttemptKeys.For(name, person?.CredentialVersion ?? Guid.Empty, network);
            TimeSpan wait = keys.Reserve(transaction, now);
            return new PasswordAttempt(wait > TimeSpan.Zero ? AccessStatus.SlowDown : AccessStatus.Accepted, person, keys, wait);
        }, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Keys: { } reserved })
            return new(attempt.Status, retryAfter: attempt.RetryAfter);

        var (entered, (correct, replacement)) = await PasswordWork.RunAsync(() =>
        {
            bool matches = AccessPasswords.Verify(attempt.Account?.PasswordHash, password, out bool upgrade);
            return (matches, upgrade ? AccessPasswords.Hash(password) : null);
        }, cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        return await InStore((transaction, now) =>
        {
            if (!correct || transaction.Read<AccessAccount>(name) is not { } person ||
                person.CredentialVersion != attempt.Account?.CredentialVersion ||
                person.ChallengeVersion != attempt.Account.ChallengeVersion)
                return new AccessResult(AccessStatus.Rejected);

            string? challenge = _cookies.Create(transaction, now, CookieProtection.Challenge, out string digest);
            if (challenge is null)
                return new AccessResult(AccessStatus.Rejected);

            if (replacement is not null && person.PasswordHash == attempt.Account.PasswordHash)
                transaction.Write(name, person with { PasswordHash = replacement });

            transaction.Write(digest, new LoginChallenge(name, person.ChallengeVersion, reserved), now.AddMinutes(5));
            return new AccessResult(AccessStatus.Accepted, challenge);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<AccessResult> ChangePasswordAsync(AccessSession session, string oldPassword,
        string newPassword, IPAddress? network, CancellationToken cancellationToken)
    {
        if (!AccessPasswords.Fits(oldPassword, minimum: 1) || !GoodPassword(newPassword))
            return new(AccessStatus.InvalidInput);

        PasswordAttempt attempt = await ReserveForSessionAsync(session, network, secondProof: false, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Account: { } original, Keys: { } keys })
            return new(attempt.Status, retryAfter: attempt.RetryAfter);

        var (entered, fresh) = await PasswordWork.RunAsync(() =>
            AccessPasswords.Verify(original.PasswordHash, oldPassword, out _) ? AccessPasswords.Hash(newPassword) : null,
            cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        if (fresh is null)
            return new(AccessStatus.Rejected);

        AccessChange? change = await InStore((transaction, now) =>
        {
            if (transaction.Read<SessionEntry>(session.Digest) is not { } entry ||
                transaction.Read<AccessAccount>(entry.Account) is not { } person ||
                person.CredentialVersion != original.CredentialVersion)
                return null;

            transaction.Write(entry.Account, RevokeSessions(transaction, person, session.Digest) with
            {
                PasswordHash = fresh,
                CredentialVersion = Guid.NewGuid(),
                ChallengeVersion = Guid.NewGuid()
            });
            keys.Clear(transaction);
            return new AccessChange(entry.Account, AccessChangeKind.PasswordChanged, now);
        }, cancellationToken).ConfigureAwait(false);
        return new(Report(change));
    }

    private static AccessResult Busy() => new(AccessStatus.Busy, retryAfter: TimeSpan.FromSeconds(2));
}
