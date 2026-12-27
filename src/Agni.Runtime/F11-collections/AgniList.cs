using System.Globalization;

namespace Agni.Runtime;

public sealed class AgniList<T> : ISharedValue, TextBoundary.ICollection
{
    private static readonly bool s_mayHoldReferences = !typeof(T).IsValueType;
    private static readonly bool s_mayHoldParts = Handoff.MayHoldParts(typeof(T));
    private VersionedItems<T> _items;
    private volatile bool _shared;

    public AgniList(long capacity)
    {
        _items = new VersionedItems<T>(capacity <= 0 ? [] : new T[checked((int)capacity)], 0);
    }

    private AgniList(VersionedItems<T> items)
    {
        _items = items;
    }

    internal static AgniList<T> Holding(T[] items) => new(new VersionedItems<T>(items, items.Length));

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    object?[] TextBoundary.ICollection.BoundaryItems()
    {
        ArraySegment<T> items = _items.Flat();
        var copy = new object?[items.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = items[i];
        }

        return copy;
    }

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniList<T>(_items.Count);

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        foreach (object? item in items)
        {
            Append((T)item!);
        }
    }

    public long Length => _items.Count;

    public bool IsShared => _shared;

    public AgniList<T> Add(T item) => AddAt(item, default);

    public AgniList<T> AddAt(T item, SourceLocation location)
    {
        Append(item, location);
        return this;
    }

    public T Get(long index, SourceLocation location) => _items[CheckedAccess.Index(index, _items.Count, location)];

    public T ItemAt(int index) =>
        (uint)index < (uint)_items.Count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));

    public AgniList<T> Slice(long start, long end, SourceLocation location)
    {
        if (start < 0 || end < start || end > _items.Count)
        {
            CheckedSlice.Fail(start, end, _items.Count, location);
        }

        int length = (int)(end - start);
        T[] items = _items.Range((int)start, length, length);
        return Holding(items);
    }

    public AgniList<T> Push(T item) => Push(item, default);

    public AgniList<T> Push(T item, SourceLocation location) => PushAt(item, SizeLimit.LegacyLocation(location));

    public AgniList<T> PushAt(T item, SourceLocation location)
    {
        if (!_shared)
        {
            Append(item, location);
            return this;
        }

        var target = new AgniList<T>(_items.Fork());
        target.Append(item, location);
        return target;
    }

    public AgniOption<T> TryGet(long index)
    {
        if (index < 0 || index >= _items.Count)
        {
            return new AgniNone<T>();
        }

        T item = _items[(int)index];
        if (item is ISharedValue shared)
        {
            shared.MarkShared();
        }

        return new AgniSome<T>(item);
    }

    void ISharedValue.MarkShared() => _shared = true;

    bool TextBoundary.ICollection.MayHoldParts => s_mayHoldParts;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat() => Holding(_items.Range(0, _items.Count, _items.Count));

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            T item = _items[i];
            if (DeepShare.CanHoldCollections(item))
            {
                pending.Push(item!);
            }
        }
    }

    public AgniList<T> Set(long index, T item, SourceLocation location)
    {
        int at = CheckedAccess.Index(index, _items.Count, location);
        AgniList<T> target = _shared ? new AgniList<T>(_items.Fork()) : this;
        target._items.Set(at, item);
        return target;
    }

    public AgniList<T> Sort() => AgniOrder.Sort(this);

    public bool IsSorted() => AgniOrder.IsSorted(_items.Each());

    public bool SameItemsGeneric(AgniList<T> other) =>
        SameItems(other, value => AgniOrder.EqualityHash(value), (left, right) => AgniOrder.EqualCompiled(left, right));

    public bool SameItems(AgniList<T> other, Func<T, long> hash, Func<T, T, bool> equal)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Length == other.Length && ItemCounts.Same(_items.Flat(), other._items.Flat(), hash, equal);
    }

    public AgniList<T> Share()
    {
        _shared = true;
        return this;
    }

    public override string ToString() =>
        "[" + string.Join(", ", _items.Flat().Select(static item => Convert.ToString(item, CultureInfo.InvariantCulture))) + "]";

    private void Append(T item, SourceLocation location = default)
    {
        if (_items.Count >= SizeLimit.LargestCollection)
        {
            SizeLimit.TooLarge("list", "items", SizeLimit.LargestCollection, location);
        }

        _items.Push(item);
    }
}
