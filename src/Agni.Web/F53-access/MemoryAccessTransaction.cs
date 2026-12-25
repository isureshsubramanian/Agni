namespace Agni.Web.Access;

internal sealed class MemoryAccessTransaction(
    Dictionary<(Type Type, string Key), MemoryAccessEntry> entries, DateTimeOffset now) : IAccessTransaction
{
    private readonly Dictionary<(Type Type, string Key), MemoryAccessEntry?> _changes = [];

    public T? Read<T>(string key) where T : class =>
        Find((typeof(T), key))?.Value as T;

    public void Write<T>(string key, T value, DateTimeOffset? expires = null) where T : class
    {
        var address = (typeof(T), key);
        _changes[address] = new(value, expires, Find(address)?.Removal);
    }

    public void Remove<T>(string key) where T : class => _changes[(typeof(T), key)] = null;

    public CancellationToken WatchRemoval<T>(string key) where T : class
    {
        var address = (typeof(T), key);
        if (Find(address) is not { } entry)
            return new CancellationToken(canceled: true);

        if (entry.Removal is { } existing)
            return existing.Token;

        var removal = new CancellationTokenSource();
        _changes[address] = entry with { Removal = removal };
        return removal.Token;
    }

    private MemoryAccessEntry? Find((Type Type, string Key) address)
    {
        MemoryAccessEntry? entry = _changes.TryGetValue(address, out var change) ? change : entries.GetValueOrDefault(address);
        return entry?.Expires <= now ? null : entry;
    }

    internal void Commit()
    {
        foreach (var (address, updated) in _changes)
        {
            var old = entries.GetValueOrDefault(address);
            if (updated is null)
                entries.Remove(address);
            else
                entries[address] = updated;

            if (old?.Removal != updated?.Removal)
                AccessCancellation.Signal(old?.Removal);
        }
    }
}
