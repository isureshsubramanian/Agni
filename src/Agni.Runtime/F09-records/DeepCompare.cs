namespace Agni.Runtime;

public static class DeepCompare
{
    public static bool Equal(object? left, object? right)
    {
        if (!IsComposite(left) || !IsComposite(right))
        {
            return Leaf(left, right);
        }

        var seen = new HashSet<(object, object)>(PairComparer.Instance);
        var pending = new Stack<(object? Left, object? Right)>();
        pending.Push((left, right));
        while (pending.TryPop(out (object? Left, object? Right) pair))
        {
            object? a = pair.Left;
            object? b = pair.Right;
            if (!IsComposite(a) || !IsComposite(b))
            {
                if (!Leaf(a, b))
                {
                    return false;
                }

                continue;
            }

            if (!seen.Add((a!, b!)))
            {
                continue;
            }

            if (a!.GetType() != b!.GetType())
            {
                return false;
            }

            if (a is TextBoundary.IMemberItems members)
            {
                object?[] items = ((TextBoundary.ICollection)a).BoundaryItems();
                if (items.Length != ((TextBoundary.ICollection)b).BoundaryItems().Length || !items.All(((TextBoundary.IMemberItems)b).Has))
                {
                    return false;
                }

                continue;
            }

            if (a is TextBoundary.IKeyedItems)
            {
                object?[] entries = ((TextBoundary.ICollection)a).BoundaryItems();
                if (entries.Length != ((TextBoundary.ICollection)b).BoundaryItems().Length)
                {
                    return false;
                }

                var keyed = (TextBoundary.IKeyedItems)b;
                for (int i = 0; i < entries.Length; i += 2)
                {
                    if (!keyed.TryValue(entries[i]!, out object? other))
                    {
                        return false;
                    }

                    pending.Push((entries[i + 1], other));
                }

                continue;
            }

            object?[] first = Parts(a);
            object?[] second = Parts(b);
            if (first.Length != second.Length)
            {
                return false;
            }

            for (int i = first.Length - 1; i >= 0; i--)
            {
                pending.Push((first[i], second[i]));
            }
        }

        return true;
    }

    public static long Hash(object? value)
    {
        if (!IsComposite(value))
        {
            return ItemCounts.HashItem(value);
        }

        var done = new Dictionary<object, long>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(object Value, bool Ready)>();
        pending.Push((value!, false));
        while (pending.TryPop(out (object Value, bool Ready) entry))
        {
            object current = entry.Value;
            if (done.ContainsKey(current))
            {
                continue;
            }

            object?[] parts = Parts(current);
            if (!entry.Ready)
            {
                pending.Push((current, true));
                foreach (object? part in parts)
                {
                    if (IsComposite(part) && !done.ContainsKey(part!))
                    {
                        pending.Push((part!, false));
                    }
                }

                continue;
            }

            long PartHash(object? part) => IsComposite(part) ? done[part!] : ItemCounts.HashItem(part);
            long hash = parts.Length;
            if (current is TextBoundary.IKeyedItems)
            {
                for (int i = 0; i < parts.Length; i += 2)
                {
                    hash ^= ItemCounts.CombineItemHashes(PartHash(parts[i]), PartHash(parts[i + 1]));
                }
            }
            else if (current is TextBoundary.IMemberItems)
            {
                foreach (object? part in parts)
                {
                    hash ^= PartHash(part);
                }
            }
            else
            {
                hash = ItemCounts.CombineItemHashes(hash, current.GetType().GetHashCode());
                foreach (object? part in parts)
                {
                    hash = ItemCounts.CombineItemHashes(hash, PartHash(part));
                }
            }

            done[current] = hash;
        }

        return done[value!];
    }

    private static bool IsComposite(object? value) => value is IAgniData or TextBoundary.ICollection;

    private static bool Leaf(object? left, object? right) => (left, right) switch
    {
        (long a, long b) => a == b,
        (byte a, byte b) => a == b,
        (double a, double b) => a == b,
        (bool a, bool b) => a == b,
        (string a, string b) => string.Equals(a, b, StringComparison.Ordinal),
        (null, null) => true,
        (double, _) or (_, double) => false,
        _ => ReferenceEquals(left, right),
    };

    private static object?[] Parts(object value) => value is TextBoundary.ICollection collection
        ? collection.BoundaryItems()
        : ValueText.ShapeOf((IAgniData)value).Read(value);

    private sealed class PairComparer : IEqualityComparer<(object, object)>
    {
        public static readonly PairComparer Instance = new();

        public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);

        public int GetHashCode((object, object) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item1), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item2));
    }
}
