namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private static readonly TimeSpan s_useWriteInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_learnInterval = TimeSpan.FromSeconds(1);
    private readonly Lock _learnGate = new();
    private Task? _learning;
    private long _learned;

    public ValueTask<AccessResult> CompleteSignInAsync(IEnumerable<string?> cookieHeaders, string? code,
        CancellationToken cancellationToken)
    {
        string? challengeCookie = AccessCookies.Read(cookieHeaders, AccessCookies.ChallengeName);
        string? previousCookie = AccessCookies.Read(cookieHeaders, AccessCookies.SessionName);
        return InStore(async (transaction, now, token) =>
        {
            string? challengeDigest = await _cookies.OpenAsync(transaction, challengeCookie, CookieProtection.Challenge, token)
                .ConfigureAwait(false);
            if (challengeDigest is null ||
                await transaction.FindChallengeAsync(challengeDigest, token).ConfigureAwait(false) is not { } challenge ||
                await transaction.FindPersonAsync(challenge.Person, forUpdate: true, token).ConfigureAwait(false) is not { } person ||
                challenge.ChallengeVersion != person.ChallengeVersion)
                return new AccessResult(AccessStatus.Rejected);

            if (await _cookies.CreateAsync(transaction, now, CookieProtection.Session, token).ConfigureAwait(false) is not { } session)
                return new AccessResult(AccessStatus.Rejected);

            SecondProof proof = await CheckSecondProofAsync(transaction, now, person, code, token).ConfigureAwait(false);
            if (proof.Result.Status != AccessStatus.Accepted)
                return proof.Result;

            AccessAccount joined = await FinishJoiningAsync(transaction, proof.Person, token).ConfigureAwait(false);
            string? previous = await _cookies.OpenAsync(transaction, previousCookie, CookieProtection.Session, token).ConfigureAwait(false);
            if (previous is not null)
                await transaction.RemoveSessionAsync(previous, token).ConfigureAwait(false);

            var entry = new SessionEntry(session.Digest, person.Number, person.Id, now, now, null);
            await transaction.AddSessionAsync(entry, SessionExpiry(entry), token).ConfigureAwait(false);
            await transaction.RemoveChallengeAsync(challengeDigest, token).ConfigureAwait(false);
            await challenge.Attempts.ClearAsync(transaction, token).ConfigureAwait(false);
            return new AccessResult(AccessStatus.Accepted, session.Value) { KnownBrowser = _browsers.Create(joined, now) };
        }, cancellationToken);
    }

    private static async ValueTask<AccessAccount> FinishJoiningAsync(IAccessTransaction transaction, AccessAccount person, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> roles = await transaction.ReadRolesAsync(person.Number, cancellationToken).ConfigureAwait(false);
        if (roles.Contains(AccessMarks.MailedPassword, StringComparer.Ordinal))
            await transaction.RemoveRoleAsync(person.Number, AccessMarks.MailedPassword, cancellationToken).ConfigureAwait(false);

        if (!roles.Contains(AccessMarks.Joining, StringComparer.Ordinal))
            return person;

        await transaction.RemoveRoleAsync(person.Number, AccessMarks.Joining, cancellationToken).ConfigureAwait(false);
        AccessAccount joined = person with { CredentialVersion = Guid.NewGuid() };
        await transaction.UpdatePersonAsync(joined, cancellationToken).ConfigureAwait(false);
        return joined;
    }

    public async ValueTask<AccessSession?> FindSessionAsync(IEnumerable<string?> cookieHeaders, CancellationToken cancellationToken)
    {
        string? cookie = AccessCookies.Read(cookieHeaders, AccessCookies.SessionName);
        if (!await IsSignedSessionAsync(cookie, cancellationToken).ConfigureAwait(false))
            return null;

        return await InStore(async (transaction, now, token) =>
        {
            string? digest = await _cookies.OpenAsync(transaction, cookie, CookieProtection.Session, token).ConfigureAwait(false);
            if (digest is null)
                return null;

            CancellationToken revoked = transaction.WatchSession(digest);
            if (await transaction.FindSessionAsync(digest, forUpdate: false, token).ConfigureAwait(false) is not { } session)
            {
                transaction.EndWatch(digest);
                return null;
            }

            if (now - session.Used >= s_useWriteInterval)
                await transaction.TouchSessionAsync(digest, SessionExpiry(session with { Used = now }), token).ConfigureAwait(false);

            return new AccessSession(session.PersonId, session.Person, digest, revoked);
        }, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<bool> IsSessionActiveAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore(async (transaction, _, token) =>
            await transaction.FindSessionAsync(session.Digest, forUpdate: false, token).ConfigureAwait(false) is not null,
            cancellationToken);

    public ValueTask<bool> SignOutAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore((transaction, _, token) => transaction.RemoveSessionAsync(session.Digest, token), cancellationToken);

    public ValueTask<bool> SignOutEverywhereAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore(async (transaction, _, token) =>
        {
            if (await LockSessionAsync(transaction, session.Digest, token).ConfigureAwait(false) is not { Person: var person })
                return false;

            await transaction.RemoveSessionsAsync(person.Number, null, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with { ChallengeVersion = Guid.NewGuid() }, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private async ValueTask<bool> IsSignedSessionAsync(string? cookie, CancellationToken cancellationToken)
    {
        if (_cookies.IsSigned(cookie, CookieProtection.Session) is { } known)
            return known;

        await LearnKeysAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return _cookies.IsSigned(cookie, CookieProtection.Session) == true;
    }

    private Task LearnKeysAsync()
    {
        lock (_learnGate)
        {
            if (_learning is null || (_learning.IsCompleted && (!_learning.IsCompletedSuccessfully || _clock.GetElapsedTime(_learned) >= s_learnInterval)))
            {
                _learned = _clock.GetTimestamp();
                _learning = Task.Run(async () => _cookies.Learn(await InStore(
                    (transaction, _, token) => transaction.ListCookieKeysAsync(token), CancellationToken.None).ConfigureAwait(false)));
            }

            return _learning;
        }
    }

    internal static DateTimeOffset SessionExpiry(SessionEntry session)
    {
        DateTimeOffset idleEnd = session.Used.AddHours(1);
        DateTimeOffset hardEnd = session.Started.AddHours(24);
        return idleEnd < hardEnd ? idleEnd : hardEnd;
    }
}
