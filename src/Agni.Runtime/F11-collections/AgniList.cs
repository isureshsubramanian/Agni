using System.Globalization;

namespace Agni.Runtime;

public sealed class AgniList<T> : ISharedValue, TextBoundary.ICollection
{
    private static readonly bool s_mayHoldReferences = !typeof(T).IsValueType;
    private static readonly bool s_mayHoldParts = Handoff.MayHoldParts(typeof(T));
    private T[] _items;
    private int _count;
    private volatile bool _shared;

    public AgniList(long capacity)
    {
        _items = capacity <= 0 ? [] : new T[checked((int)capacity)];
    }

    private AgniList(T[] items, int count)
    {
        _items = items;
        _count = count;
    }

    internal static AgniList<T> Holding(T[] items) => new(items, items.Length);

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    object?[] TextBoundary.ICollection.BoundaryItems()
    {
        T[] items = _items;
        int count = Math.Min(_count, items.Length);
        var copy = new object?[count];
        for (int i = 0; i < count; i++)
        {
            copy[i] = items[i];
        }

        return copy;
    }

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniList<T>(_count);

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        foreach (object? item in items)
        {
            Append((T)item!);
        }
    }

    public long Length => _count;

    public bool IsShared => _shared;

    public AgniList<T> Add(T item)
    {
        Append(item);
        return this;
    }

    public T Get(long index, SourceLocation location) => _items[CheckedAccess.Index(index, _count, location)];

    public T ItemAt(int index) =>
        (uint)index < (uint)_count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));

    public AgniList<T> Slice(long start, long end, SourceLocation location)
    {
        if (start < 0 || end < start || end > _count)
        {
            CheckedSlice.Fail(start, end, _count, location);
        }

        int length = (int)(end - start);
        var items = new T[length];
        Array.Copy(_items, (int)start, items, 0, length);
        return new AgniList<T>(items, length);
    }

    public AgniList<T> Push(T item)
    {
        if (_count >= SizeLimit.LargestCollection)
        {
            SizeLimit.TooLarge("list", "items", SizeLimit.LargestCollection);
        }

        AgniList<T> target = _shared ? Copy(_count + 1) : this;
        target.Append(item);
        return target;
    }

    public AgniOption<T> TryGet(long index)
    {
        if (index < 0 || index >= _count)
        {
            return new AgniNone<T>();
        }

        T item = _items[index];
        if (item is ISharedValue shared)
        {
            shared.MarkShared();
        }

        return new AgniSome<T>(item);
    }

    void ISharedValue.MarkShared() => _shared = true;

    bool TextBoundary.ICollection.MayHoldParts => s_mayHoldParts;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat() => Copy(_count);

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        for (int i = 0; i < _count; i++)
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
        int at = CheckedAccess.Index(index, _count, location);
        AgniList<T> target = _shared ? Copy(_count) : this;
        target._items[at] = item;
        return target;
    }

    public AgniList<T> Sort() => AgniOrder.Sort(this);

    public bool IsSorted() => AgniOrder.IsSorted(_items.Take(_count));

    public bool SameItemsGeneric(AgniList<T> other) =>
        SameItems(other, value => AgniOrder.EqualityHash(value), (left, right) => AgniOrder.EqualCompiled(left, right));

    public bool SameItems(AgniList<T> other, Func<T, long> hash, Func<T, T, bool> equal)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ItemCounts.Same(new ArraySegment<T>(_items, 0, _count), new ArraySegment<T>(other._items, 0, other._count), hash, equal);
    }

    public AgniList<T> Share()
    {
        _shared = true;
        return this;
    }

    public override string ToString() =>
        "[" + string.Join(", ", _items.Take(_count).Select(static item => Convert.ToString(item, CultureInfo.InvariantCulture))) + "]";

    private AgniList<T> Copy(int capacity)
    {
        T[] source = _items;
        int count = Math.Min(_count, source.Length);
        var items = new T[Math.Max(Math.Max(capacity, count), 4)];
        Array.Copy(source, items, count);
        return new AgniList<T>(items, count);
    }

    private void Append(T item)
    {
        if (_count == _items.Length)
        {
            if (_count >= SizeLimit.LargestCollection)
            {
                SizeLimit.TooLarge("list", "items", SizeLimit.LargestCollection);
            }

            Array.Resize(ref _items, SizeLimit.Grown(_items.Length));
        }

        _items[_count++] = item;
    }
}
