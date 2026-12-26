using System.Net;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    public async ValueTask<SignedInPerson?> IdentifyAsync(IEnumerable<string?> cookieHeaders, CancellationToken cancellationToken)
    {
        string? cookie = AccessCookies.Read(cookieHeaders, AccessCookies.SessionName);
        if (!await IsSignedSessionAsync(cookie, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await InStore(async (transaction, now, token) =>
        {
            string? digest = await _cookies.OpenAsync(transaction, cookie, CookieProtection.Session, token).ConfigureAwait(false);
            if (digest is null)
            {
                return null;
            }

            CancellationToken revoked = transaction.WatchSession(digest);
            if (await transaction.FindSessionAsync(digest, forUpdate: false, token).ConfigureAwait(false) is not { } session ||
                await transaction.FindPersonAsync(session.Person, forUpdate: false, token).ConfigureAwait(false) is not { } person)
            {
                transaction.EndWatch(digest);
                return null;
            }

            IReadOnlyList<string> roles = await transaction.ReadRolesAsync(person.Number, token).ConfigureAwait(false);
            if (roles.Contains(AccessMarks.Closed, StringComparer.Ordinal))
            {
                await transaction.RemoveSessionsAsync(person.Number, null, token).ConfigureAwait(false);
                return null;
            }

            if (now - session.Used >= s_useWriteInterval)
            {
                await transaction.TouchSessionAsync(digest, SessionExpiry(session with { Used = now }), token).ConfigureAwait(false);
            }

            return new SignedInPerson(new AccessSession(person.Id, person.Number, digest, revoked), person.Name,
                [.. roles.Where(static role => !AccessMarks.IsMark(role))], session.Started);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<AccessResult> ProveAgainAsync(AccessSession session, string password, string? code, IPAddress? network,
        CancellationToken cancellationToken)
    {
        if (!AccessPasswords.Fits(password, minimum: 1))
        {
            return new AccessResult(AccessStatus.InvalidInput);
        }

        PasswordAttempt attempt = await ReserveForSessionAsync(session, network, secondProof: false, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Account: { } original, Keys: { } keys })
        {
            return new AccessResult(attempt.Status, retryAfter: attempt.RetryAfter);
        }

        var (entered, correct) = await PasswordWork.RunAsync(PasswordOwner.Person(original.Name),
            () => AccessPasswords.Verify(original.PasswordHash, password, out _), cancellationToken).ConfigureAwait(false);
        if (!entered)
        {
            return Busy();
        }

        if (!correct)
        {
            return new AccessResult(AccessStatus.Rejected);
        }

        return await InStore(async (transaction, now, token) =>
        {
            if (await LockSessionAsync(transaction, session.Digest, token).ConfigureAwait(false) is not { Person: var person } ||
                person.CredentialVersion != original.CredentialVersion)
            {
                return new AccessResult(AccessStatus.Rejected);
            }

            SecondProof proof = await CheckSecondProofAsync(transaction, now, person, code, token).ConfigureAwait(false);
            if (proof.Result.Status != AccessStatus.Accepted)
            {
                return proof.Result;
            }

            if (await _cookies.CreateAsync(transaction, now, CookieProtection.Session, token).ConfigureAwait(false) is not { } renewed)
            {
                return new AccessResult(AccessStatus.Rejected);
            }

            await transaction.RemoveSessionAsync(session.Digest, token).ConfigureAwait(false);
            var entry = new SessionEntry(renewed.Digest, person.Number, person.Id, now, now, null);
            await transaction.AddSessionAsync(entry, SessionExpiry(entry), token).ConfigureAwait(false);
            await keys.ClearAsync(transaction, token).ConfigureAwait(false);
            return new AccessResult(AccessStatus.Accepted, renewed.Value);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal ValueTask<bool> HoldsItsKeyAsync(CancellationToken cancellationToken) =>
        InStore(async (transaction, now, token) =>
            await _cookies.CreateAsync(transaction, now, CookieProtection.Session, token).ConfigureAwait(false) is not null, cancellationToken);

    internal ValueTask<bool> FitsItsKeyAsync(CancellationToken cancellationToken) =>
        InStore((transaction, _, token) => _cookies.FitsAsync(transaction, token), cancellationToken);

    internal bool IsGoodPassword(string? password) => password is not null && GoodPassword(password);
}
