namespace Agni.Runtime;

public static class ItemCounts
{
    public static long HashItem(object? value) => value switch
    {
        long whole => HashBits(whole),
        double real => HashBits(real == 0 ? 0 : BitConverter.DoubleToInt64Bits(real)),
        _ => value?.GetHashCode() ?? 0,
    };

    private static int HashBits(long bits) => HashCode.Combine((int)bits, (int)(bits >> 32));

    public static long CombineItemHashes(long first, long second) => HashCode.Combine(first, second);

    public static bool Same<T>(
        IReadOnlyCollection<T> first,
        IReadOnlyCollection<T> second,
        Func<T, long> hash,
        Func<T, T, bool> equal)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(hash);
        ArgumentNullException.ThrowIfNull(equal);

        if (first.Count != second.Count)
        {
            return false;
        }

        var counts = new Dictionary<Item<T>, int>(new ItemComparer<T>(equal));
        foreach (T value in first)
        {
            if (equal(value, value))
            {
                var item = new Item<T>(value, (int)hash(value));
                counts.TryGetValue(item, out int count);
                counts[item] = count + 1;
            }
        }

        foreach (T value in second)
        {
            if (!equal(value, value))
            {
                continue;
            }

            var item = new Item<T>(value, (int)hash(value));
            if (!counts.TryGetValue(item, out int count))
            {
                return false;
            }

            if (count == 1)
            {
                counts.Remove(item);
            }
            else
            {
                counts[item] = count - 1;
            }
        }

        return counts.Count == 0;
    }

    private readonly record struct Item<T>(T Value, int Hash);

    private sealed class ItemComparer<T>(Func<T, T, bool> equal) : IEqualityComparer<Item<T>>
    {
        public bool Equals(Item<T> x, Item<T> y) => equal(x.Value, y.Value);

        public int GetHashCode(Item<T> item) => item.Hash;
    }
}
