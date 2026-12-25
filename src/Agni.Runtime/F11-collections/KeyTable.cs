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

    private KeyTable(Entry[] entries, int[] first, int used)
    {
        _entries = entries;
        _first = first;
        _used = used;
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
        KeyTable<TKey> table = count == _entries.Length ? Grown(count)
            : Interlocked.CompareExchange(ref _used, count + 1, count) == count ? this
            : Copy(count);
        table.Link(count, key, KeyHash<TKey>.Of(key));
        return table;
    }

    private KeyTable<TKey> Grown(int count)
    {
        var table = new KeyTable<TKey>(SizeLimit.Grown(count)) { _used = count + 1 };
        for (int i = 0; i < count; i++)
        {
            table.Link(i, _entries[i].Key, _entries[i].Hash);
        }

        return table;
    }

    private KeyTable<TKey> Copy(int count)
    {
        int[] first = [.. _first];
        Interlocked.MemoryBarrier();
        Entry[] entries = [.. _entries];
        for (int i = 0; i < first.Length; i++)
        {
            while (first[i] > count)
            {
                first[i] = entries[first[i] - 1].Next;
            }
        }

        Array.Clear(entries, count, entries.Length - count);
        return new KeyTable<TKey>(entries, first, count + 1);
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
