using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AgniWeb.Front;

internal sealed record SessionInfo(
    byte[] Fingerprint,
    string Person,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    TimeSpan IdleTimeout,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset AbsoluteExpiresAt);

internal sealed record NewSession(string Token, SessionInfo Info);

internal interface ISessionStore
{
    Task PutAsync(SessionInfo session, CancellationToken cancellationToken);
    Task<SessionInfo?> FindAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken);
    Task<bool> EndAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken);
    Task<int> EndAllOfPersonAsync(string person, CancellationToken cancellationToken);
    Task<IReadOnlyList<SessionInfo>> ListOfPersonAsync(string person, CancellationToken cancellationToken);
}

internal sealed class SessionTokens
{
    public const int TokenBytes = 32;
    public const int MaxSessionsPerPerson = 10;

    private readonly ISessionStore store;
    private readonly TimeSpan idleTimeout;
    private readonly TimeSpan longestLife;
    private readonly TimeProvider time;
    private readonly int encodedTokenLength;

    public SessionTokens(ISessionStore store, TimeSpan idleTimeout, TimeSpan longestLife, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (idleTimeout <= TimeSpan.Zero || idleTimeout > CookieAlphabet.MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(idleTimeout), "Session idle timeout must be positive and at most 365 days.");
        }

        if (longestLife < idleTimeout || longestLife > CookieAlphabet.MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(longestLife), "Session longest life must be at least the idle timeout and at most 365 days.");
        }

        this.store = store;
        this.idleTimeout = idleTimeout;
        this.longestLife = longestLife;
        this.time = time ?? TimeProvider.System;
        encodedTokenLength = Base64Url.GetEncodedLength(TokenBytes);
    }

    public async Task<NewSession> CreateAsync(string person, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NewSession session = Issue(person);
        await store.PutAsync(session.Info, cancellationToken).ConfigureAwait(false);
        return session;
    }

    internal NewSession Issue(string person)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        byte[] random = RandomNumberGenerator.GetBytes(TokenBytes);
        string token;
        try
        {
            token = Base64Url.EncodeToString(random);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(random);
        }

        byte[] fingerprint = FingerprintOf(token);
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset absolute = now.Add(longestLife);
        DateTimeOffset idle = now.Add(idleTimeout);
        if (idle > absolute)
        {
            idle = absolute;
        }

        SessionInfo info = new(fingerprint, person, now, now, idleTimeout, idle, absolute);
        return new NewSession(token, info);
    }

    public Task<SessionInfo?> FindAsync(string? token, CancellationToken cancellationToken)
    {
        if (!TryFingerprint(token, out byte[] fingerprint))
        {
            return Task.FromResult<SessionInfo?>(null);
        }

        return store.FindAsync(fingerprint, cancellationToken);
    }

    public Task<bool> EndAsync(string? token, CancellationToken cancellationToken)
    {
        if (!TryFingerprint(token, out byte[] fingerprint))
        {
            return Task.FromResult(false);
        }

        return store.EndAsync(fingerprint, cancellationToken);
    }

    public Task<int> EndAllOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        return store.EndAllOfPersonAsync(person, cancellationToken);
    }

    public Task<IReadOnlyList<SessionInfo>> ListOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        return store.ListOfPersonAsync(person, cancellationToken);
    }

    private bool TryFingerprint(string? token, out byte[] fingerprint)
    {
        fingerprint = [];
        if (string.IsNullOrEmpty(token) || token.Length != encodedTokenLength)
        {
            return false;
        }

        byte[] decoded = new byte[TokenBytes];
        try
        {
            if (!CookieAlphabet.TryDecodeBase64Url(token, decoded, out int bytesWritten) || bytesWritten != TokenBytes)
            {
                return false;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }

        fingerprint = FingerprintOf(token);
        return true;
    }

    private static byte[] FingerprintOf(string token)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(token);
        try
        {
            return SHA256.HashData(ascii);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ascii);
        }
    }
}
