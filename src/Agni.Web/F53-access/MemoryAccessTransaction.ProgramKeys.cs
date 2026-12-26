namespace Agni.Web.Access;

internal sealed partial class MemoryAccessTransaction
{
    public ValueTask AddProgramKeyAsync(string digest, ProgramKeyEntry key, CancellationToken cancellationToken)
    {
        RequirePerson(key.Person);
        State = State with { ProgramKeys = State.ProgramKeys.Add(digest, new(new(key, Cancelled: false), key.Expires)) };
        return Done(cancellationToken);
    }

    public ValueTask<ProgramKeyEntry?> FindProgramKeyAsync(string digest, CancellationToken cancellationToken) =>
        Done(Visible(State.ProgramKeys, digest) is { Cancelled: false, Key: { } key } && !State.Roles.Contains((key.Person, AccessMarks.Closed)) ? key : null,
            cancellationToken);

    public ValueTask<ProgramKeyEntry?> FindProgramKeyAsync(Guid id, CancellationToken cancellationToken) =>
        Done(LiveProgramKeys().FirstOrDefault(key => key.Id == id), cancellationToken);

    public ValueTask<int> CountProgramKeysAsync(long person, CancellationToken cancellationToken) =>
        Done(LiveProgramKeys().Count(key => key.Person == person), cancellationToken);

    public ValueTask<IReadOnlyList<ProgramKeyEntry>> ListProgramKeysAsync(string after, int count, CancellationToken cancellationToken) =>
        Done<IReadOnlyList<ProgramKeyEntry>>([.. LiveProgramKeys().Where(key => string.CompareOrdinal(key.Number, after) > 0)
            .OrderBy(static key => key.Number, StringComparer.Ordinal).Take(count)], cancellationToken);

    public ValueTask<bool> CancelProgramKeyAsync(Guid id, CancellationToken cancellationToken) =>
        Done(Cancel(key => key.Id == id), cancellationToken);

    public ValueTask CancelProgramKeysAsync(long person, CancellationToken cancellationToken)
    {
        Cancel(key => key.Person == person);
        return Done(cancellationToken);
    }

    private IEnumerable<ProgramKeyEntry> LiveProgramKeys() =>
        State.ProgramKeys.Values.Where(row => row.Expires > now && !row.Value.Cancelled).Select(static row => row.Value.Key);

    private bool Cancel(Func<ProgramKeyEntry, bool> chosen)
    {
        KeyValuePair<string, MemoryRow<MemoryProgramKey>>[] ended = [.. State.ProgramKeys
            .Where(pair => pair.Value.Expires > now && !pair.Value.Value.Cancelled && chosen(pair.Value.Value.Key))
            .Select(static pair => KeyValuePair.Create(pair.Key, pair.Value with { Value = pair.Value.Value with { Cancelled = true } }))];
        State = State with { ProgramKeys = State.ProgramKeys.SetItems(ended) };
        return ended.Length > 0;
    }
}
