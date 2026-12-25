namespace Agni.Web.Access;

internal interface IAccessTransaction
{
    ValueTask<AccessAccount?> FindPersonAsync(string name, bool forUpdate, CancellationToken cancellationToken);

    ValueTask<AccessAccount?> FindPersonAsync(long number, bool forUpdate, CancellationToken cancellationToken);

    ValueTask<long> AddPersonAsync(AccessAccount person, CancellationToken cancellationToken);

    ValueTask UpdatePersonAsync(AccessAccount person, CancellationToken cancellationToken);

    ValueTask ReplaceRecoveryCodesAsync(long person, IReadOnlyCollection<string> digests, CancellationToken cancellationToken);

    ValueTask<bool> HasRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken);

    ValueTask<bool> RemoveRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken);

    ValueTask<SessionEntry?> FindSessionAsync(string digest, bool forUpdate, CancellationToken cancellationToken);

    ValueTask AddSessionAsync(SessionEntry session, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask<bool> TouchSessionAsync(string digest, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask SetPendingPhoneAsync(string digest, PendingPhone? pending, CancellationToken cancellationToken);

    ValueTask<bool> RemoveSessionAsync(string digest, CancellationToken cancellationToken);

    ValueTask RemoveSessionsAsync(long person, string? keep, CancellationToken cancellationToken);

    CancellationToken WatchSession(string digest);

    void EndWatch(string digest);

    ValueTask AddChallengeAsync(string digest, LoginChallenge challenge, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask<LoginChallenge?> FindChallengeAsync(string digest, CancellationToken cancellationToken);

    ValueTask RemoveChallengeAsync(string digest, CancellationToken cancellationToken);

    ValueTask<AttemptWindow?> FindCounterAsync(string key, CancellationToken cancellationToken);

    ValueTask WriteCounterAsync(string key, AttemptWindow window, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask RemoveCounterAsync(string key, CancellationToken cancellationToken);

    ValueTask<CookieSigningKey?> FindCookieKeyAsync(string id, CancellationToken cancellationToken);

    ValueTask<CookieSigningKey?> FindNewestCookieKeyAsync(CancellationToken cancellationToken);

    ValueTask AddCookieKeyAsync(CookieSigningKey key, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask AddResetCodeAsync(string digest, PasswordReset reset, DateTimeOffset expires, CancellationToken cancellationToken);

    ValueTask<PasswordReset?> FindResetCodeAsync(string digest, bool forUpdate, CancellationToken cancellationToken);

    ValueTask UseResetCodeAsync(string digest, CancellationToken cancellationToken);

    ValueTask<int> CountResetCodesAsync(long person, DateTimeOffset after, DateTimeOffset before, CancellationToken cancellationToken);
}
