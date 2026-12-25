namespace Agni.Runtime;

public sealed class AgniMap<TKey, TValue> : ISharedValue, TextBoundary.ICollection, TextBoundary.IKeyedItems
    where TKey : notnull
{
    private static readonly bool s_mayHoldReferences = !typeof(TKey).IsValueType || !typeof(TValue).IsValueType;
    private static readonly bool s_mayHoldParts = Handoff.MayHoldParts(typeof(TKey)) || Handoff.MayHoldParts(typeof(TValue));
    private readonly Dictionary<TKey, TValue> _entries;
    private readonly List<TKey> _order;
    private volatile bool _shared;

    public AgniMap(long capacity)
    {
        int size = capacity <= 0 ? 0 : checked((int)capacity);
        _entries = new Dictionary<TKey, TValue>(size, KeyHash<TKey>.Comparer);
        _order = new List<TKey>(size);
    }

    private AgniMap(Dictionary<TKey, TValue> entries, List<TKey> order)
    {
        _entries = entries;
        _order = order;
    }

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    object?[] TextBoundary.ICollection.BoundaryItems()
    {
        TKey[] keys = [.. _order];
        var items = new object?[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            TKey key = keys[i];
            items[i * 2] = key;
            items[i * 2 + 1] = _entries.TryGetValue(key, out TValue? value) ? value : default;
        }

        return items;
    }

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniMap<TKey, TValue>(_order.Count);

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        for (int i = 0; i < items.Length; i += 2)
        {
            Put((TKey)items[i]!, (TValue)items[i + 1]!);
        }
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
        AgniMap<TKey, TValue> target = _shared ? new AgniMap<TKey, TValue>(new Dictionary<TKey, TValue>(_entries, KeyHash<TKey>.Comparer), [.. _order]) : this;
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

    bool TextBoundary.ICollection.MayHoldParts => s_mayHoldParts;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat()
    {
        TKey[] keys = [.. _order];
        var entries = new Dictionary<TKey, TValue>(keys.Length, KeyHash<TKey>.Comparer);
        var order = new List<TKey>(keys.Length);
        foreach (TKey key in keys)
        {
            if (_entries.TryGetValue(key, out TValue? value) && entries.TryAdd(key, value))
            {
                order.Add(key);
            }
        }

        return new AgniMap<TKey, TValue>(entries, order);
    }

    bool TextBoundary.IKeyedItems.TryValue(object key, out object? value)
    {
        if (key is TKey typed && _entries.TryGetValue(typed, out TValue? found))
        {
            value = found;
            return true;
        }

        value = null;
        return false;
    }

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        for (int i = 0; i < _order.Count; i++)
        {
            TKey key = _order[i];
            if (DeepShare.CanHoldCollections(key))
            {
                pending.Push(key);
            }

            TValue value = _entries[key];
            if (DeepShare.CanHoldCollections(value))
            {
                pending.Push(value!);
            }
        }
    }

    public AgniMap<TKey, TValue> Share()
    {
        _shared = true;
        return this;
    }

    public bool TryGet(TKey key, out TValue value) => _entries.TryGetValue(key, out value!);

    private void Put(TKey key, TValue value)
    {
        if (_entries.Count >= SizeLimit.LargestCollection && !_entries.ContainsKey(key))
        {
            SizeLimit.TooLarge("map", "keys", SizeLimit.LargestCollection);
        }

        if (_entries.TryAdd(key, value))
        {
            _order.Add(key);
            return;
        }

        _entries[key] = value;
    }
}
