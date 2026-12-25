using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    public ValueTask<AccessResult> CompleteSignInAsync(IEnumerable<string?> cookieHeaders, string? code,
        CancellationToken cancellationToken)
    {
        string? challengeCookie = AccessCookies.Read(cookieHeaders, AccessCookies.ChallengeName);
        return InStore((transaction, now) =>
        {
            string? challengeDigest = _cookies.Open(transaction, challengeCookie, CookieProtection.Challenge);
            if (challengeDigest is null || transaction.Read<LoginChallenge>(challengeDigest) is not { } challenge ||
                transaction.Read<AccessAccount>(challenge.Account) is not { } person ||
                challenge.ChallengeVersion != person.ChallengeVersion)
                return new AccessResult(AccessStatus.Rejected);

            AccessResult proof = CheckSecondProof(transaction, now, challenge.Account, person, code, out person);
            if (proof.Status != AccessStatus.Accepted)
                return proof;

            string? session = _cookies.Create(transaction, now, CookieProtection.Session, out string sessionDigest);
            if (session is null)
                return new AccessResult(AccessStatus.Rejected);

            transaction.Write(challenge.Account, person);
            string? previous = _cookies.Open(transaction,
                AccessCookies.Read(cookieHeaders, AccessCookies.SessionName), CookieProtection.Session);
            if (previous is not null)
                EndSession(transaction, previous);

            person = transaction.Read<AccessAccount>(challenge.Account)!;
            person = person with
            {
                Sessions = person.Sessions.Where(digest => transaction.Read<SessionEntry>(digest) is not null)
                    .ToImmutableHashSet(StringComparer.Ordinal).Add(sessionDigest)
            };

            transaction.Write(challenge.Account, person);
            var sessionEntry = new SessionEntry(challenge.Account, person.Id, now, now);
            transaction.Write(sessionDigest, sessionEntry, SessionExpiry(sessionEntry));
            transaction.Remove<LoginChallenge>(challengeDigest);
            challenge.Attempts.Clear(transaction);
            return new AccessResult(AccessStatus.Accepted, session);
        }, cancellationToken);
    }

    public ValueTask<AccessSession?> FindSessionAsync(IEnumerable<string?> cookieHeaders, CancellationToken cancellationToken)
    {
        string? cookie = AccessCookies.Read(cookieHeaders, AccessCookies.SessionName);
        return InStore((transaction, now) =>
        {
            string? digest = _cookies.Open(transaction, cookie, CookieProtection.Session);
            if (digest is null || transaction.Read<SessionEntry>(digest) is not { } session)
                return null;

            if (now - session.Used >= TimeSpan.FromMinutes(1))
            {
                session = session with { Used = now };
                transaction.Write(digest, session, SessionExpiry(session));
            }

            return new AccessSession(session.AccountId, digest, transaction.WatchRemoval<SessionEntry>(digest));
        }, cancellationToken);
    }

    public ValueTask<bool> IsSessionActiveAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore((transaction, _) => transaction.Read<SessionEntry>(session.Digest) is not null, cancellationToken);

    public ValueTask<bool> SignOutAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore((transaction, _) => EndSession(transaction, session.Digest), cancellationToken);

    public ValueTask<bool> SignOutEverywhereAsync(AccessSession session, CancellationToken cancellationToken) =>
        InStore((transaction, _) =>
        {
            var entry = transaction.Read<SessionEntry>(session.Digest);
            if (entry is null || transaction.Read<AccessAccount>(entry.Account) is not { } person)
                return false;

            transaction.Write(entry.Account, RevokeSessions(transaction, person) with { ChallengeVersion = Guid.NewGuid() });
            return true;
        }, cancellationToken);

    private static DateTimeOffset SessionExpiry(SessionEntry session)
    {
        DateTimeOffset idleEnd = session.Used.AddHours(1);
        DateTimeOffset hardEnd = session.Started.AddHours(24);
        return idleEnd < hardEnd ? idleEnd : hardEnd;
    }

    private static bool EndSession(IAccessTransaction transaction, string digest)
    {
        var session = transaction.Read<SessionEntry>(digest);
        transaction.Remove<SessionEntry>(digest);
        if (session is null)
            return false;

        if (transaction.Read<AccessAccount>(session.Account) is { } person)
            transaction.Write(session.Account, person with { Sessions = person.Sessions.Remove(digest) });

        return true;
    }

    private static AccessAccount RevokeSessions(IAccessTransaction transaction, AccessAccount person, string? keep = null)
    {
        foreach (string digest in person.Sessions)
        {
            if (digest != keep)
                transaction.Remove<SessionEntry>(digest);
        }

        return person with { Sessions = keep is null ? [] : [keep] };
    }
}
