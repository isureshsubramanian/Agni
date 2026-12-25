using System.Numerics;

namespace Agni.Runtime;

internal sealed class SetStore<T>
    where T : notnull
{
    private const int Smallest = 4;
    private const int ItemWeight = 16;
    private const int SpareWeight = 256;
    private const int NeverRemoved = int.MaxValue;
    private readonly int[] _first;
    private readonly Key[] _keys;
    private readonly Stay[] _stays;
    private int _keyCount;
    private int _version;
    private long _live;
    private long _dead;

    public SetStore(int capacity)
    {
        int size = Math.Max(capacity, Smallest);
        _keys = new Key[size];
        _stays = new Stay[size];
        _first = new int[BitOperations.RoundUpToPowerOf2((uint)Math.Min(size, 1 << 30))];
    }

    public int Used { get; private set; }

    public int Capacity => _stays.Length;

    public bool IsWorn => _dead > _live + SpareWeight || _version >= NeverRemoved - 2;

    public bool Contains(T item, int version) => FindStay(FindKey(item, KeyHash<T>.Of(item)), version) >= 0;

    public bool TryAdd(T item, int version)
    {
        if (Used == _stays.Length || !TryClaim(version))
        {
            return false;
        }

        int hash = KeyHash<T>.Of(item);
        int at = FindKey(item, hash);
        bool isNew = at < 0;
        at = isNew ? _keyCount : at;
        int older = isNew ? -1 : _keys[at].Latest;
        _stays[Used] = new Stay { Key = at, Added = version + 1, Removed = NeverRemoved, Older = older, Jump = JumpFrom(older), Depth = older < 0 ? 1 : _stays[older].Depth + 1 };
        if (isNew)
        {
            ref int first = ref _first[hash & (_first.Length - 1)];
            _keys[at] = new Key { Item = item, Hash = hash, Next = first, Latest = Used };
            _keyCount++;
            Volatile.Write(ref first, _keyCount);
        }
        else
        {
            Volatile.Write(ref _keys[at].Latest, Used);
        }

        _live += Weight(item);
        Used++;
        return true;
    }

    public bool TryRemove(T item, int version)
    {
        int at = FindStay(FindKey(item, KeyHash<T>.Of(item)), version);
        if (at < 0 || !TryClaim(version))
        {
            return false;
        }

        Volatile.Write(ref _stays[at].Removed, version + 1);
        _live -= Weight(item);
        _dead += Weight(item);
        return true;
    }

    public T[] Items(int version, int count)
    {
        var items = new T[count];
        int found = 0;
        for (int i = 0; found < count; i++)
        {
            ref Stay stay = ref _stays[i];
            if (Volatile.Read(ref stay.Removed) > version)
            {
                items[found++] = _keys[stay.Key].Item;
            }
        }

        return items;
    }

    private static int Weight(T item) => item is string text ? text.Length + ItemWeight : ItemWeight;

    private bool TryClaim(int version) => Interlocked.CompareExchange(ref _version, version + 1, version) == version;

    private int FindKey(T item, int hash)
    {
        int at = Volatile.Read(ref _first[hash & (_first.Length - 1)]) - 1;
        while (at >= 0)
        {
            ref Key key = ref _keys[at];
            if (key.Hash == hash && EqualityComparer<T>.Default.Equals(key.Item, item))
            {
                return at;
            }

            at = key.Next - 1;
        }

        return -1;
    }

    private int FindStay(int key, int version)
    {
        int at = key < 0 ? -1 : Volatile.Read(ref _keys[key].Latest);
        while (at >= 0 && _stays[at].Added > version)
        {
            int jump = _stays[at].Jump;
            at = jump >= 0 && _stays[jump].Added > version ? jump : _stays[at].Older;
        }

        return at >= 0 && Volatile.Read(ref _stays[at].Removed) > version ? at : -1;
    }

    private int JumpFrom(int older)
    {
        if (older < 0)
        {
            return -1;
        }

        int near = _stays[older].Jump;
        int far = near < 0 ? -1 : _stays[near].Jump;
        return _stays[older].Depth - DepthOf(near) == DepthOf(near) - DepthOf(far) ? far : older;
    }

    private int DepthOf(int stay) => stay < 0 ? 0 : _stays[stay].Depth;

    private struct Key
    {
        public T Item;
        public int Hash;
        public int Next;
        public int Latest;
    }

    private struct Stay
    {
        public int Key;
        public int Added;
        public int Removed;
        public int Older;
        public int Jump;
        public int Depth;
    }
}
