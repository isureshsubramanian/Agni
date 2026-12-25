using System.Numerics;

namespace Agni.Runtime;

internal sealed class KeyTable<TKey>
    where TKey : notnull
{
    private readonly Entry[] _entries;
    private readonly int[] _first;
    private int _used;

    public KeyTable(int capacity)
    {
        _entries = new Entry[capacity];
        _first = new int[BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(capacity, 4, 1 << 30))];
    }

    public TKey this[int index] => _entries[index].Key;

    public int Find(TKey key, int count)
    {
        ArgumentNullException.ThrowIfNull(key);
        int hash = KeyHash<TKey>.Of(key);
        int at = Volatile.Read(ref _first[hash & (_first.Length - 1)]) - 1;
        while (at >= 0)
        {
            ref Entry entry = ref _entries[at];
            if (at < count && entry.Hash == hash && EqualityComparer<TKey>.Default.Equals(entry.Key, key))
            {
                return at;
            }

            at = entry.Next - 1;
        }

        return -1;
    }

    public KeyTable<TKey> With(TKey key, int count)
    {
        KeyTable<TKey> table = this;
        if (count == _entries.Length || Interlocked.CompareExchange(ref _used, count + 1, count) != count)
        {
            table = new KeyTable<TKey>(count == _entries.Length ? SizeLimit.Grown(count) : count + 1);
            for (int i = 0; i < count; i++)
            {
                table.Link(i, _entries[i].Key, _entries[i].Hash);
            }

            table._used = count + 1;
        }

        table.Link(count, key, KeyHash<TKey>.Of(key));
        return table;
    }

    private void Link(int index, TKey key, int hash)
    {
        ref int first = ref _first[hash & (_first.Length - 1)];
        _entries[index] = new Entry { Key = key, Hash = hash, Next = first };
        Volatile.Write(ref first, index + 1);
    }

    private struct Entry
    {
        public TKey Key;
        public int Hash;
        public int Next;
    }
}
