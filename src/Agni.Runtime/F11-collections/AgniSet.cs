namespace Agni.Runtime;

public sealed class AgniSet<T> : ISharedValue, TextBoundary.ICollection, TextBoundary.IMemberItems
    where T : notnull
{
    private static readonly bool s_mayHoldReferences = !typeof(T).IsValueType;
    private readonly HashSet<T> _members;
    private readonly List<T> _order;
    private volatile bool _shared;

    public AgniSet(AgniList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _members = [];
        _order = [];
        for (int i = 0; i < items.Length; i++)
        {
            T item = items.ItemAt(i);
            if (_members.Add(item))
            {
                _order.Add(item);
            }
        }
    }

    public AgniSet<T> Add(T item)
    {
        if (_order.Count >= SizeLimit.LargestCollection && !_members.Contains(item))
        {
            SizeLimit.TooLarge("set", "items", SizeLimit.LargestCollection);
        }

        var result = new AgniSet<T>(Items());
        if (result._members.Add(item))
        {
            result._order.Add(item);
        }

        return result;
    }

    public AgniSet<T> Remove(T item)
    {
        var result = new AgniSet<T>(Items());
        result._members.Remove(item);
        result._order.Remove(item);
        return result;
    }

    bool TextBoundary.ICollection.MayHoldReferences => s_mayHoldReferences;

    bool TextBoundary.ICollection.MayHoldParts => false;

    TextBoundary.ICollection TextBoundary.ICollection.CloneFlat() => this;

    bool TextBoundary.IMemberItems.Has(object? item) => item is T typed && _members.Contains(typed);

    object?[] TextBoundary.ICollection.BoundaryItems() =>
        [.. _order.Select(static item => (object?)item)];

    TextBoundary.ICollection TextBoundary.ICollection.EmptyCopy() => new AgniSet<T>(new AgniList<T>(0));

    void TextBoundary.ICollection.Fill(object?[] items)
    {
        foreach (object? value in items)
        {
            var item = (T)value!;
            if (_members.Add(item))
            {
                _order.Add(item);
            }
        }
    }

    public long Length => _order.Count;

    public bool IsShared => _shared;

    public bool Contains(T item) => _members.Contains(item);

    void ISharedValue.MarkShared() => _shared = true;

    void ISharedValue.EnqueueChildren(Stack<object> pending)
    {
        for (int i = 0; i < _order.Count; i++)
        {
            T item = _order[i];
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

    public AgniList<T> Items()
    {
        var items = new AgniList<T>(_order.Count);
        foreach (T item in _order)
        {
            items.Add(item);
        }

        return items;
    }
}
