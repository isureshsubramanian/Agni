namespace Agni.Runtime;

public sealed class AgniMap<TKey, TValue> : ISharedValue, TextBoundary.ICollection, TextBoundary.IKeyedItems
    where TKey : notnull
{
    private static readonly bool s_mayHoldReferences = !typeof(TKey).IsValueType || !typeof(TValue).IsValueType;
    private static readonly bool s_mayHoldParts = Handoff.MayHoldParts(typeof(TKey)) || Handoff.MayHoldParts(typeof(TValue));
    private const int CheapToCopy = 32;
    private readonly Dictionary<TKey, TValue>? _entries;
    private readonly List<TKey> _order = [];
    private bool _copied;
    private KeyTable<TKey>? _keys;
    private VersionedItems<TValue> _values;
    private AgniMap<TKey, TValue>? _indexed;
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
        _copied = true;
    }

    private AgniMap(KeyTable<TKey> keys, VersionedItems<TValue> values)
    {
        _keys = keys;
        _values = values;
    }

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    object?[] TextBoundary.ICollection.BoundaryItems()
    {
        TKey[] keys = KeyArray();
        var items = new object?[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            TKey key = keys[i];
            items[i * 2] = key;
            items[i * 2 + 1] = TryGet(key, out TValue value) ? value : default;
        }

        return items;
    }

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniMap<TKey, TValue>(Length);

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        for (int i = 0; i < items.Length; i += 2)
        {
            Put((TKey)items[i]!, (TValue)items[i + 1]!);
        }
    }

    public long Length => _entries?.Count ?? _values.Count;

    public bool IsShared => _shared;

    public AgniMap<TKey, TValue> Add(TKey key, TValue value) => AddAt(key, value, default);

    public AgniMap<TKey, TValue> AddAt(TKey key, TValue value, SourceLocation location)
    {
        Put(key, value, location);
        return this;
    }

    public TValue Value(TKey key) => TryGet(key, out TValue value) ? value : throw new KeyNotFoundException();

    public bool ContainsKey(TKey key) => _entries?.ContainsKey(key) ?? _keys!.Find(key, _values.Count) >= 0;

    public AgniOption<TValue> Get(TKey key) =>
        TryGet(key, out TValue value) ? new AgniSome<TValue>(value) : new AgniNone<TValue>();

    public AgniMap<TKey, TValue> Set(TKey key, TValue value) => Set(key, value, default);

    public AgniMap<TKey, TValue> Set(TKey key, TValue value, SourceLocation location) =>
        SetAt(key, value, SizeLimit.LegacyLocation(location));

    public AgniMap<TKey, TValue> SetAt(TKey key, TValue value, SourceLocation location)
    {
        AgniMap<TKey, TValue> target = _shared ? Fork() : this;
        target.Put(key, value, location);
        return target;
    }

    public AgniList<TKey> Keys() => AgniList<TKey>.Holding(KeyArray());

    void ISharedValue.MarkShared() => _shared = true;

    bool TextBoundary.ICollection.MayHoldParts => s_mayHoldParts;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat()
    {
        TKey[] keys = KeyArray();
        var entries = new Dictionary<TKey, TValue>(keys.Length, KeyHash<TKey>.Comparer);
        var order = new List<TKey>(keys.Length);
        foreach (TKey key in keys)
        {
            if (TryGet(key, out TValue value) && entries.TryAdd(key, value))
            {
                order.Add(key);
            }
        }

        return new AgniMap<TKey, TValue>(entries, order) { _copied = false };
    }

    bool TextBoundary.IKeyedItems.TryValue(object key, out object? value)
    {
        if (key is TKey typed && TryGet(typed, out TValue found))
        {
            value = found;
            return true;
        }

        value = null;
        return false;
    }

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        foreach (TKey key in KeyArray())
        {
            if (DeepShare.CanHoldCollections(key))
            {
                pending.Push(key);
            }

            TValue value = Value(key);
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

    public bool TryGet(TKey key, out TValue value)
    {
        if (_entries is { } entries)
        {
            return entries.TryGetValue(key, out value!);
        }

        int at = _keys!.Find(key, _values.Count);
        value = at < 0 ? default! : _values[at];
        return at >= 0;
    }

    private TKey[] KeyArray()
    {
        if (_entries is not null)
        {
            return [.. _order];
        }

        var keys = new TKey[_values.Count];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = _keys![i];
        }

        return keys;
    }

    private AgniMap<TKey, TValue> Fork()
    {
        if (_entries is not { } entries)
        {
            return new AgniMap<TKey, TValue>(_keys!, _values.Fork());
        }

        if (!_copied || entries.Count <= CheapToCopy)
        {
            return new AgniMap<TKey, TValue>(new Dictionary<TKey, TValue>(entries, KeyHash<TKey>.Comparer), [.. _order]);
        }

        if (Volatile.Read(ref _indexed) is { } indexed)
        {
            return indexed.Fork();
        }

        var keys = new KeyTable<TKey>(SizeLimit.Grown(entries.Count));
        var values = new VersionedItems<TValue>(new TValue[SizeLimit.Grown(entries.Count)], 0);
        foreach (TKey key in _order)
        {
            if (!entries.TryGetValue(key, out TValue? value))
            {
                return new AgniMap<TKey, TValue>(new Dictionary<TKey, TValue>(entries, KeyHash<TKey>.Comparer), [.. _order]);
            }

            keys = keys.With(key, values.Count);
            values.Push(value);
        }

        var made = new AgniMap<TKey, TValue>(keys, values);
        return (Interlocked.CompareExchange(ref _indexed, made, null) ?? made).Fork();
    }

    private void Put(TKey key, TValue value, SourceLocation location = default)
    {
        if (Length >= SizeLimit.LargestCollection && !ContainsKey(key))
        {
            SizeLimit.TooLarge("map", "keys", SizeLimit.LargestCollection, location);
        }

        if (_entries is null)
        {
            int at = _keys!.Find(key, _values.Count);
            if (at >= 0)
            {
                _values.Set(at, value);
                return;
            }

            _keys = _keys.With(key, _values.Count);
            _values.Push(value);
            return;
        }

        if (_entries.TryAdd(key, value))
        {
            _order.Add(key);
            return;
        }

        _entries[key] = value;
    }
}
