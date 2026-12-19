namespace Agni.Runtime;

public sealed class AgniMap<TKey, TValue>
    where TKey : notnull
{
    private Dictionary<TKey, TValue> _entries;
    private bool _shared;

    public AgniMap(long capacity)
    {
        _entries = new Dictionary<TKey, TValue>(capacity <= 0 ? 0 : checked((int)capacity));
    }

    private AgniMap(Dictionary<TKey, TValue> entries)
    {
        _entries = entries;
    }

    public long Length => _entries.Count;

    public bool IsShared => _shared;

    public AgniMap<TKey, TValue> Add(TKey key, TValue value)
    {
        _entries[key] = value;
        return this;
    }

    public bool ContainsKey(TKey key) => _entries.ContainsKey(key);

    public AgniOption<TValue> Get(TKey key) =>
        _entries.TryGetValue(key, out TValue? value) ? new AgniSome<TValue>(value) : new AgniNone<TValue>();

    public AgniMap<TKey, TValue> Set(TKey key, TValue value)
    {
        AgniMap<TKey, TValue> target = _shared ? new AgniMap<TKey, TValue>(new Dictionary<TKey, TValue>(_entries)) : this;
        target._entries[key] = value;
        return target;
    }

    public AgniMap<TKey, TValue> Share()
    {
        _shared = true;
        return this;
    }

    public bool TryGet(TKey key, out TValue value) => _entries.TryGetValue(key, out value!);
}
