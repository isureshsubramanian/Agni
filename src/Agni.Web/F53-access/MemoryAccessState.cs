using System.Collections.Immutable;

namespace Agni.Web.Access;

internal sealed record MemoryAccessState(
    long LastNumber,
    ImmutableDictionary<long, AccessAccount> People,
    ImmutableDictionary<string, long> Names,
    ImmutableHashSet<(long Person, string Digest)> RecoveryCodes,
    ImmutableDictionary<string, MemoryRow<SessionEntry>> Sessions,
    ImmutableDictionary<string, MemoryRow<LoginChallenge>> Challenges,
    ImmutableDictionary<string, MemoryRow<AttemptWindow>> Counters,
    ImmutableDictionary<string, MemoryRow<CookieSigningKey>> CookieKeys,
    ImmutableDictionary<string, MemoryRow<MemoryResetCode>> ResetCodes,
    ImmutableHashSet<(long Person, string Role)> Roles,
    ImmutableDictionary<string, MemoryRow<MemoryProgramKey>> ProgramKeys)
{
    internal static MemoryAccessState Empty { get; } = new(0,
        ImmutableDictionary<long, AccessAccount>.Empty,
        ImmutableDictionary.Create<string, long>(StringComparer.Ordinal),
        [],
        ImmutableDictionary.Create<string, MemoryRow<SessionEntry>>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string, MemoryRow<LoginChallenge>>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string, MemoryRow<AttemptWindow>>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string, MemoryRow<CookieSigningKey>>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string, MemoryRow<MemoryResetCode>>(StringComparer.Ordinal),
        [],
        ImmutableDictionary.Create<string, MemoryRow<MemoryProgramKey>>(StringComparer.Ordinal));

    internal MemoryAccessState WithoutExpired(DateTimeOffset now, out IReadOnlyList<string> endedSessions)
    {
        endedSessions = [.. Sessions.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key)];
        return this with
        {
            Sessions = Sessions.RemoveRange(endedSessions),
            Challenges = Live(Challenges, now),
            Counters = Live(Counters, now),
            CookieKeys = Live(CookieKeys, now),
            ResetCodes = Live(ResetCodes, now),
            ProgramKeys = Live(ProgramKeys, now)
        };
    }

    private static ImmutableDictionary<string, MemoryRow<T>> Live<T>(ImmutableDictionary<string, MemoryRow<T>> rows, DateTimeOffset now) =>
        rows.RemoveRange(rows.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray());
}
