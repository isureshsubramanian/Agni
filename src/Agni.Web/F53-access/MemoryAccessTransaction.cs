using System.Collections.Immutable;

namespace Agni.Web.Access;

internal sealed partial class MemoryAccessTransaction(MemoryAccessState state, DateTimeOffset now, SessionWatches watches) : IAccessTransaction
{
    private readonly List<string> _endedSessions = [];

    internal Func<AccessAccount, CancellationToken, ValueTask<AccessAccount?>>? KeepPerson { get; init; }

    internal MemoryAccessState State { get; private set; } = state;

    internal IReadOnlyList<string> EndedSessions => _endedSessions;

    public ValueTask<AccessAccount?> FindPersonAsync(string name, bool forUpdate, CancellationToken cancellationToken) =>
        Done(State.Names.TryGetValue(name, out long number) ? State.People.GetValueOrDefault(number) : null, cancellationToken);

    public ValueTask<AccessAccount?> FindPersonAsync(long number, bool forUpdate, CancellationToken cancellationToken) =>
        Done(State.People.GetValueOrDefault(number), cancellationToken);

    public async ValueTask<long> AddPersonAsync(AccessAccount person, CancellationToken cancellationToken)
    {
        if (State.Names.ContainsKey(person.Name) || State.People.Values.Any(other => other.Id == person.Id))
            throw new InvalidOperationException("The person already exists.");

        AccessAccount? kept = KeepPerson is null ? null : await KeepPerson(person, cancellationToken).ConfigureAwait(false);
        long number = kept?.Number ?? State.LastNumber + 1;
        State = State with
        {
            LastNumber = Math.Max(number, State.LastNumber),
            People = State.People.Add(number, (kept ?? person) with { Number = number }),
            Names = State.Names.Add(person.Name, number)
        };
        return await Done(number, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask UpdatePersonAsync(AccessAccount person, CancellationToken cancellationToken)
    {
        if (State.People.GetValueOrDefault(person.Number) is { } stored && stored.Name == person.Name && stored.Id == person.Id)
            State = State with { People = State.People.SetItem(person.Number, person) };

        return Done(cancellationToken);
    }

    public ValueTask ReplaceRecoveryCodesAsync(long person, IReadOnlyCollection<string> digests, CancellationToken cancellationToken)
    {
        RequirePerson(person);
        State = State with
        {
            RecoveryCodes = State.RecoveryCodes.Except(State.RecoveryCodes.Where(code => code.Person == person))
                .Union(digests.Select(digest => (person, digest)))
        };
        return Done(cancellationToken);
    }

    public ValueTask<bool> HasRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken) =>
        Done(State.RecoveryCodes.Contains((person, digest)), cancellationToken);

    public ValueTask<bool> RemoveRecoveryCodeAsync(long person, string digest, CancellationToken cancellationToken)
    {
        bool present = State.RecoveryCodes.Contains((person, digest));
        State = State with { RecoveryCodes = State.RecoveryCodes.Remove((person, digest)) };
        return Done(present, cancellationToken);
    }

    public ValueTask<SessionEntry?> FindSessionAsync(string digest, bool forUpdate, CancellationToken cancellationToken) =>
        Done(Visible(State.Sessions, digest) is { } session && State.People.GetValueOrDefault(session.Person) is { } person
            ? session with { PersonId = person.Id, Pending = session.Pending?.Until > now ? session.Pending : null }
            : null, cancellationToken);

    public ValueTask AddSessionAsync(SessionEntry session, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        RequirePerson(session.Person);
        if (State.Sessions.ContainsKey(session.Digest))
            throw new InvalidOperationException("The session already exists.");

        State = State with { Sessions = State.Sessions.Add(session.Digest, new(session, expires)) };
        return Done(cancellationToken);
    }

    public ValueTask<bool> TouchSessionAsync(string digest, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        if (Visible(State.Sessions, digest) is not { } session || now - session.Used < TimeSpan.FromMinutes(1))
            return Done(false, cancellationToken);

        State = State with { Sessions = State.Sessions.SetItem(digest, new(session with { Used = now }, expires)) };
        return Done(true, cancellationToken);
    }

    public ValueTask SetPendingPhoneAsync(string digest, PendingPhone? pending, CancellationToken cancellationToken)
    {
        if (State.Sessions.GetValueOrDefault(digest) is { } row && row.Expires > now)
            State = State with { Sessions = State.Sessions.SetItem(digest, row with { Value = row.Value with { Pending = pending } }) };

        return Done(cancellationToken);
    }

    public ValueTask<bool> RemoveSessionAsync(string digest, CancellationToken cancellationToken)
    {
        bool present = Visible(State.Sessions, digest) is not null;
        if (State.Sessions.ContainsKey(digest))
        {
            State = State with { Sessions = State.Sessions.Remove(digest) };
            _endedSessions.Add(digest);
        }

        return Done(present, cancellationToken);
    }

    public ValueTask RemoveSessionsAsync(long person, string? keep, CancellationToken cancellationToken)
    {
        string[] ended = [.. State.Sessions.Where(pair => pair.Value.Value.Person == person && pair.Key != keep).Select(pair => pair.Key)];
        State = State with { Sessions = State.Sessions.RemoveRange(ended) };
        _endedSessions.AddRange(ended);
        return Done(cancellationToken);
    }

    public CancellationToken WatchSession(string digest) =>
        Visible(State.Sessions, digest) is null ? new CancellationToken(canceled: true) : watches.Watch(digest);

    public void EndWatch(string digest) => _endedSessions.Add(digest);

    public ValueTask AddChallengeAsync(string digest, LoginChallenge challenge, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        RequirePerson(challenge.Person);
        State = State with { Challenges = State.Challenges.Add(digest, new(challenge, expires)) };
        return Done(cancellationToken);
    }

    public ValueTask<LoginChallenge?> FindChallengeAsync(string digest, CancellationToken cancellationToken) =>
        Done(Visible(State.Challenges, digest), cancellationToken);

    public ValueTask RemoveChallengeAsync(string digest, CancellationToken cancellationToken)
    {
        State = State with { Challenges = State.Challenges.Remove(digest) };
        return Done(cancellationToken);
    }

    public ValueTask<AttemptWindow?> FindCounterAsync(string key, CancellationToken cancellationToken) =>
        Done(Visible(State.Counters, key), cancellationToken);

    public ValueTask WriteCounterAsync(string key, AttemptWindow window, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        State = State with { Counters = State.Counters.SetItem(key, new(window, expires)) };
        return Done(cancellationToken);
    }

    public ValueTask RemoveCounterAsync(string key, CancellationToken cancellationToken)
    {
        State = State with { Counters = State.Counters.Remove(key) };
        return Done(cancellationToken);
    }

    public ValueTask<CookieSigningKey?> FindCookieKeyAsync(string id, CancellationToken cancellationToken) =>
        Done(Visible(State.CookieKeys, id), cancellationToken);

    public ValueTask<CookieSigningKey?> FindNewestCookieKeyAsync(CancellationToken cancellationToken) =>
        Done(State.CookieKeys.Values.Where(row => row.Expires > now).Select(row => row.Value)
            .OrderByDescending(key => key.Created).ThenBy(key => key.Id, StringComparer.Ordinal).FirstOrDefault(), cancellationToken);

    public ValueTask<IReadOnlyList<CookieSigningKey>> ListCookieKeysAsync(CancellationToken cancellationToken) =>
        Done<IReadOnlyList<CookieSigningKey>>([.. State.CookieKeys.Values.Where(row => row.Expires > now).Select(row => row.Value)], cancellationToken);

    public ValueTask AddCookieKeyAsync(CookieSigningKey key, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        State = State with { CookieKeys = State.CookieKeys.Add(key.Id, new(key, expires)) };
        return Done(cancellationToken);
    }

    public ValueTask AddResetCodeAsync(string digest, PasswordReset reset, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        RequirePerson(reset.Person);
        State = State with { ResetCodes = State.ResetCodes.Add(digest, new(new(reset, Used: false), expires)) };
        return Done(cancellationToken);
    }

    public ValueTask<PasswordReset?> FindResetCodeAsync(string digest, bool forUpdate, CancellationToken cancellationToken) =>
        Done(Visible(State.ResetCodes, digest) is { Used: false } code ? code.Reset : null, cancellationToken);

    public ValueTask UseResetCodeAsync(string digest, CancellationToken cancellationToken)
    {
        if (State.ResetCodes.GetValueOrDefault(digest) is { } row)
            State = State with { ResetCodes = State.ResetCodes.SetItem(digest, row with { Value = row.Value with { Used = true } }) };

        return Done(cancellationToken);
    }

    public ValueTask<int> CountResetCodesAsync(long person, DateTimeOffset after, DateTimeOffset before, CancellationToken cancellationToken) =>
        Done(State.ResetCodes.Values.Count(row => row.Value.Reset.Person == person &&
            row.Value.Reset.Issued > after && row.Value.Reset.Issued < before), cancellationToken);

    public ValueTask<bool> HasLiveResetCodeAsync(long person, CancellationToken cancellationToken) =>
        Done(State.ResetCodes.Values.Any(row => row.Value.Reset.Person == person && !row.Value.Used && row.Expires > now), cancellationToken);

    private void RequirePerson(long person)
    {
        if (!State.People.ContainsKey(person))
            throw new InvalidOperationException("The person does not exist.");
    }

    private T? Visible<T>(ImmutableDictionary<string, MemoryRow<T>> rows, string key) where T : class =>
        rows.GetValueOrDefault(key) is { } row && row.Expires > now ? row.Value : null;

    private static ValueTask<T> Done<T>(T value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(value);
    }

    private static ValueTask Done(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }
}
