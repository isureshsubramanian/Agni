namespace Agni.Runtime;

public sealed class AgniMap<TKey, TValue> : ISharedValue
    where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _entries;
    private readonly List<TKey> _order;
    private bool _shared;

    public AgniMap(long capacity)
    {
        int size = capacity <= 0 ? 0 : checked((int)capacity);
        _entries = new Dictionary<TKey, TValue>(size);
        _order = new List<TKey>(size);
    }

    private AgniMap(Dictionary<TKey, TValue> entries, List<TKey> order)
    {
        _entries = entries;
        _order = order;
    }

    public long Length => _entries.Count;

    public bool IsShared => _shared;

    public AgniMap<TKey, TValue> Add(TKey key, TValue value)
    {
        Put(key, value);
        return this;
    }

    public TValue Value(TKey key) => _entries[key];

    public bool ContainsKey(TKey key) => _entries.ContainsKey(key);

    public AgniOption<TValue> Get(TKey key) =>
        _entries.TryGetValue(key, out TValue? value) ? new AgniSome<TValue>(value) : new AgniNone<TValue>();

    public AgniMap<TKey, TValue> Set(TKey key, TValue value)
    {
        AgniMap<TKey, TValue> target = _shared ? new AgniMap<TKey, TValue>(new Dictionary<TKey, TValue>(_entries), [.. _order]) : this;
        target.Put(key, value);
        return target;
    }

    public AgniList<TKey> Keys()
    {
        var keys = new AgniList<TKey>(_order.Count);
        foreach (TKey key in _order)
        {
            keys.Add(key);
        }

        return keys;
    }

    void ISharedValue.MarkShared() => _shared = true;

    public AgniMap<TKey, TValue> Share()
    {
        _shared = true;
        return this;
    }

    public bool TryGet(TKey key, out TValue value) => _entries.TryGetValue(key, out value!);

    private void Put(TKey key, TValue value)
    {
        if (_entries.TryAdd(key, value))
        {
            _order.Add(key);
            return;
        }

        _entries[key] = value;
    }
}
