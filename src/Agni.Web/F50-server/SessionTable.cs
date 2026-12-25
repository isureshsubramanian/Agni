using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Agni.Web;

public sealed class SessionTable(TimeProvider clock) : IWhoIsAsking
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(1);

    public static readonly TimeSpan LifeLimit = TimeSpan.FromHours(24);

    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ProgramKey> _keys = new(StringComparer.Ordinal);

    private long _nextSweep;

    public int Count => _sessions.Count;

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public string SignIn(PersonSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Sweep();
        string number = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessions[Hash(number)] = new Entry(session, clock.GetUtcNow());
        return number;
    }

    public bool Knows(string sessionNumber) => _sessions.ContainsKey(Hash(sessionNumber));

    public void Change(string sessionNumber, Func<PersonSession, PersonSession> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        string hash = Hash(sessionNumber);
        while (_sessions.TryGetValue(hash, out Entry? entry) && !_sessions.TryUpdate(hash, new Entry(change(entry.Session), entry.Used), entry))
        {
        }
    }

    public void SignOut(string sessionNumber) => _sessions.TryRemove(Hash(sessionNumber), out _);

    public void AddKey(string key, ProgramKey programKey) => _keys[Hash(key)] = programKey;

    public ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken)
    {
        string hash = Hash(sessionNumber);
        if (!_sessions.TryGetValue(hash, out Entry? entry))
        {
            return ValueTask.FromResult<PersonSession?>(null);
        }

        DateTimeOffset now = clock.GetUtcNow();
        if (Ended(entry, now))
        {
            _sessions.TryRemove(new KeyValuePair<string, Entry>(hash, entry));
            return ValueTask.FromResult<PersonSession?>(null);
        }

        _sessions.TryUpdate(hash, new Entry(entry.Session, now), entry);
        return ValueTask.FromResult<PersonSession?>(entry.Session);
    }

    public ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken)
    {
        bool found = _keys.TryGetValue(Hash(key), out ProgramKey? programKey);
        bool usable = found && !programKey!.Cancelled && programKey.Ends > clock.GetUtcNow();
        return ValueTask.FromResult(usable ? programKey : null);
    }

    private static bool Ended(Entry entry, DateTimeOffset now) => now - entry.Used > IdleLimit || now - entry.Session.Made > LifeLimit;

    private void Sweep()
    {
        DateTimeOffset now = clock.GetUtcNow();
        long due = Interlocked.Read(ref _nextSweep);
        if (now.UtcTicks < due || Interlocked.CompareExchange(ref _nextSweep, (now + SweepEvery).UtcTicks, due) != due)
        {
            return;
        }

        foreach (KeyValuePair<string, Entry> session in _sessions)
        {
            if (Ended(session.Value, now))
            {
                _sessions.TryRemove(session);
            }
        }
    }

    private sealed record Entry(PersonSession Session, DateTimeOffset Used);
}
