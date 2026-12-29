using AgniWeb.Front;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Tests.Cookies;

internal sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset now = start;

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan by) => now = now.Add(by);
}

internal static class TestContext
{
    public static DefaultHttpContext Create(bool https = true, string method = "GET", int port = 5180)
    {
        DefaultHttpContext context = new();
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Scheme = https ? "https" : "http";
        context.Request.Method = method;
        context.Request.Headers.Host = $"localhost:{port}";
        return context;
    }
}

internal sealed class InMemorySessionStore(TimeProvider time) : ISessionStore
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, SessionInfo> byFingerprint = new(StringComparer.Ordinal);
    private long orderCounter;
    private readonly Dictionary<string, long> orderByFingerprint = new(StringComparer.Ordinal);

    public Task PutAsync(SessionInfo session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();
        string key = KeyOf(session.Fingerprint);
        DateTimeOffset now = time.GetUtcNow();

        lock (gate)
        {
            PruneExpired(now);
            List<(string Key, SessionInfo Info, long Order)> owned = [];
            foreach ((string existingKey, SessionInfo existing) in byFingerprint)
            {
                if (string.Equals(existing.Person, session.Person, StringComparison.Ordinal))
                {
                    owned.Add((existingKey, existing, orderByFingerprint[existingKey]));
                }
            }

            if (owned.Count >= SessionTokens.MaxSessionsPerPerson)
            {
                owned.Sort(static (a, b) =>
                {
                    int cmp = a.Info.CreatedAt.CompareTo(b.Info.CreatedAt);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });
                int removeCount = owned.Count - SessionTokens.MaxSessionsPerPerson + 1;
                for (int i = 0; i < removeCount; i++)
                {
                    RemoveLocked(owned[i].Key);
                }
            }

            byFingerprint[key] = session with { Fingerprint = [.. session.Fingerprint] };
            orderByFingerprint[key] = ++orderCounter;
        }

        return Task.CompletedTask;
    }

    public Task<SessionInfo?> FindAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string key = KeyOf(fingerprint.Span);
        DateTimeOffset now = time.GetUtcNow();

        lock (gate)
        {
            if (!byFingerprint.TryGetValue(key, out SessionInfo? current))
            {
                return Task.FromResult<SessionInfo?>(null);
            }

            if (IsExpired(current, now))
            {
                RemoveLocked(key);
                return Task.FromResult<SessionInfo?>(null);
            }

            DateTimeOffset nextIdle = now.Add(current.IdleTimeout);
            if (nextIdle > current.AbsoluteExpiresAt)
            {
                nextIdle = current.AbsoluteExpiresAt;
            }

            SessionInfo updated = current with
            {
                LastSeenAt = now,
                IdleExpiresAt = nextIdle,
                Fingerprint = [.. current.Fingerprint],
            };
            byFingerprint[key] = updated;
            return Task.FromResult<SessionInfo?>(updated);
        }
    }

    public Task<bool> EndAsync(ReadOnlyMemory<byte> fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string key = KeyOf(fingerprint.Span);
        lock (gate)
        {
            return Task.FromResult(RemoveLocked(key));
        }
    }

    public Task<int> EndAllOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            List<string> matches = [];
            foreach ((string key, SessionInfo info) in byFingerprint)
            {
                if (string.Equals(info.Person, person, StringComparison.Ordinal))
                {
                    matches.Add(key);
                }
            }

            foreach (string key in matches)
            {
                RemoveLocked(key);
            }

            return Task.FromResult(matches.Count);
        }
    }

    public Task<IReadOnlyList<SessionInfo>> ListOfPersonAsync(string person, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = time.GetUtcNow();
        lock (gate)
        {
            PruneExpired(now);
            List<(SessionInfo Info, long Order)> owned = [];
            foreach ((string key, SessionInfo info) in byFingerprint)
            {
                if (string.Equals(info.Person, person, StringComparison.Ordinal))
                {
                    owned.Add((info with { Fingerprint = [.. info.Fingerprint] }, orderByFingerprint[key]));
                }
            }

            owned.Sort(static (a, b) =>
            {
                int cmp = a.Info.CreatedAt.CompareTo(b.Info.CreatedAt);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });

            return Task.FromResult<IReadOnlyList<SessionInfo>>([.. owned.Select(static item => item.Info)]);
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        List<string> expired = [];
        foreach ((string key, SessionInfo info) in byFingerprint)
        {
            if (IsExpired(info, now))
            {
                expired.Add(key);
            }
        }

        foreach (string key in expired)
        {
            RemoveLocked(key);
        }
    }

    private bool RemoveLocked(string key)
    {
        orderByFingerprint.Remove(key);
        return byFingerprint.Remove(key);
    }

    private static bool IsExpired(SessionInfo info, DateTimeOffset now) =>
        now >= info.IdleExpiresAt || now >= info.AbsoluteExpiresAt;

    private static string KeyOf(ReadOnlySpan<byte> fingerprint) => Convert.ToHexString(fingerprint);
}
