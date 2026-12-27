namespace Agni.Runtime;

public sealed class AgniSet<T> : ISharedValue, TextBoundary.ICollection, TextBoundary.IMemberItems
    where T : notnull
{
    private const int LargestSpare = 64;
    private static readonly bool s_mayHoldReferences = !typeof(T).IsValueType;
    private SetStore<T> _store;
    private int _version;
    private int _count;
    private volatile bool _shared;

    public AgniSet(AgniList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _store = new SetStore<T>((int)items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            Put(items.ItemAt(i));
        }

        if (_store.Capacity > LargestSpare && _store.Used < _store.Capacity / 4)
        {
            _store = Copy(_count)._store;
        }
    }

    private AgniSet(SetStore<T> store, int version, int count)
    {
        _store = store;
        _version = version;
        _count = count;
    }

    public AgniSet<T> Add(T item) => Add(item, default);

    public AgniSet<T> Add(T item, SourceLocation location) => AddAt(item, SizeLimit.LegacyLocation(location));

    public AgniSet<T> AddAt(T item, SourceLocation location)
    {
        if (Contains(item))
        {
            return this;
        }

        if (_count >= SizeLimit.LargestCollection)
        {
            SizeLimit.TooLarge("set", "items", SizeLimit.LargestCollection, location);
        }

        if (!_store.IsWorn && _store.TryAdd(item, _version))
        {
            return new AgniSet<T>(_store, _version + 1, _count + 1);
        }

        AgniSet<T> copy = Copy(SizeLimit.Grown(_count));
        copy.Put(item);
        return copy;
    }

    public AgniSet<T> Remove(T item)
    {
        if (!Contains(item))
        {
            return this;
        }

        if (!_store.IsWorn && _store.TryRemove(item, _version))
        {
            var left = new AgniSet<T>(_store, _version + 1, _count - 1);
            return _store.IsWorn ? left.Copy(_count) : left;
        }

        AgniSet<T> copy = Copy(_count);
        copy._store.TryRemove(item, copy._version);
        copy._version++;
        copy._count--;
        return copy;
    }

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    bool TextBoundary.ICollection.MayHoldParts => false;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat() => this;

    bool TextBoundary.IMemberItems.Has(object? item) => item is T typed && Contains(typed);

    object?[] TextBoundary.ICollection.BoundaryItems() =>
        Array.ConvertAll(_store.Items(_version, _count), static item => (object?)item);

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniSet<T>(new AgniList<T>(0));

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        foreach (object? value in items)
        {
            Put((T)value!);
        }
    }

    public long Length => _count;

    public bool IsShared => _shared;

    public bool Contains(T item) => _store.Contains(item, _version);

    void ISharedValue.MarkShared() => _shared = true;

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        foreach (T item in _store.Items(_version, _count))
        {
            if (DeepShare.CanHoldCollections(item))
            {
                pending.Push(item);
            }
        }
    }

    public AgniSet<T> Share()
    {
        _shared = true;
        return this;
    }

    public AgniList<T> Items() => AgniList<T>.Holding(_store.Items(_version, _count));

    private AgniSet<T> Copy(int capacity)
    {
        var copy = new AgniSet<T>(new SetStore<T>(capacity), 0, 0);
        foreach (T item in _store.Items(_version, _count))
        {
            copy.Put(item);
        }

        return copy;
    }

    private void Put(T item)
    {
        if (Contains(item))
        {
            return;
        }

        if (!_store.TryAdd(item, _version))
        {
            _store = Copy(SizeLimit.Grown(_count))._store;
            _version = _count;
            _store.TryAdd(item, _version);
        }

        _version++;
        _count++;
    }
}
