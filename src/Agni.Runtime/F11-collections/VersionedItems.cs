namespace Agni.Runtime;

internal struct VersionedItems<T>
{
    private const int CheapToCopy = 32;
    private const int TurnsBeforeFlat = 8;
    private T[]? _items;
    private BlockTree<T> _tree;
    private int _count;
    private int _changedInPlace;
    private bool _copied;
    private AppendClaim? _claim;

    public VersionedItems(T[] items, int count)
    {
        _items = items;
        _count = count;
    }

    public readonly int Count => _count;

    public readonly T this[int index] => _items is { } items ? items[index] : _tree[index];

    public VersionedItems<T> Fork()
    {
        if (_items is not null && _claim is null)
        {
            Interlocked.CompareExchange(ref _claim, new AppendClaim(_count), null);
        }

        VersionedItems<T> fork = this;
        fork._changedInPlace = 0;
        return fork;
    }

    public void Push(T item)
    {
        if (_items is { } items && _claim is null)
        {
            if (_count == items.Length)
            {
                Array.Resize(ref _items, SizeLimit.Grown(_count));
            }

            _items![_count] = item;
        }
        else if (_items is not null && _count < _items.Length && _claim!.TryTake(_count))
        {
            _items[_count] = item;
        }
        else if (_items is null || (_copied && _count > CheapToCopy && _count < _items.Length))
        {
            ChangeTree(_count, item);
        }
        else
        {
            _copied |= _count < _items.Length;
            Detach(_count < _items.Length ? _count + 1 : SizeLimit.Grown(_count));
            _items[_count] = item;
        }

        _count++;
    }

    public void Set(int index, T item)
    {
        if (_items is null || (_claim is not null && _copied && _count > CheapToCopy))
        {
            ChangeTree(index, item);
            return;
        }

        if (_claim is not null)
        {
            Detach(_count);
            _copied = true;
        }

        _items[index] = item;
    }

    public readonly ArraySegment<T> Flat() =>
        _items is { } items ? new ArraySegment<T>(items, 0, Math.Min(_count, items.Length)) : new ArraySegment<T>(Range(0, _count, _count));

    public readonly IEnumerable<T> Each()
    {
        VersionedItems<T> items = this;
        return Walk(items);

        static IEnumerable<T> Walk(VersionedItems<T> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                yield return items[i];
            }
        }
    }

    public readonly T[] Range(int start, int length, int capacity)
    {
        var range = new T[capacity];
        if (_items is { } items)
        {
            Array.Copy(items, start, range, 0, length);
        }
        else
        {
            _tree.CopyTo(start, range.AsSpan(0, length));
        }

        return range;
    }

    private void ChangeTree(int index, T item)
    {
        if (_items is { } items)
        {
            _tree = BlockTree<T>.Of(items.AsSpan(0, _count));
            _items = null;
            _claim = null;
        }
        else if (++_changedInPlace > (_count / TurnsBeforeFlat) + 1)
        {
            Detach(SizeLimit.Grown(_count));
            _items[index] = item;
            return;
        }

        _tree = _tree.With(index, item);
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_items))]
    private void Detach(int capacity)
    {
        _items = Range(0, _count, capacity);
        _tree = default;
        _claim = null;
        _changedInPlace = 0;
    }
}

internal sealed class AppendClaim(int used)
{
    private int _used = used;

    public bool TryTake(int count) => Interlocked.CompareExchange(ref _used, count + 1, count) == count;
}
