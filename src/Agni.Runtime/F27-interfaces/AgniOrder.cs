using System.Collections.Immutable;

namespace Agni.Runtime;

public static class AgniOrder
{
    public static bool Less(object? left, object? right) => (left, right) switch
    {
        (long a, long b) => a < b,
        (byte a, byte b) => a < b,
        (double a, double b) => a < b,
        (string a, string b) => AgniText.Compare(a, b) < 0,
        _ => throw new InvalidOperationException("These values cannot be put in order."),
    };

    public static bool LessOrEqual(object? left, object? right) => (left, right) switch
    {
        (long a, long b) => a <= b,
        (byte a, byte b) => a <= b,
        (double a, double b) => a <= b,
        (string a, string b) => AgniText.Compare(a, b) <= 0,
        _ => throw new InvalidOperationException("These values cannot be put in order."),
    };

    public static bool Equal(object? left, object? right) => Equal(left, right, null);

    public static bool Equal(object? left, object? right, Func<object, object, bool>? equalData) => (left, right) switch
    {
        (long a, long b) => a == b,
        (byte a, byte b) => a == b,
        (double a, double b) => a == b,
        (bool a, bool b) => a == b,
        (string a, string b) => string.Equals(a, b, StringComparison.Ordinal),
        (ImmutableList<object?> a, ImmutableList<object?> b) => EqualLists(a, b, equalData),
        (null, null) => true,
        (null, _) or (_, null) => false,
        _ => equalData?.Invoke(left, right) ?? throw new InvalidOperationException("These values need a data equality function."),
    };

    public static bool EqualCompiled(object? left, object? right) => DeepCompare.Equal(left, right);

    public static bool EqualCompiled(object? left, object? right, SourceLocation location) => DeepCompare.Equal(left, right);

    public static long EqualityHash(object? value) => value switch
    {
        long or byte or double or bool or string => ItemCounts.HashItem(value),
        _ => DeepCompare.Hash(value),
    };

    public static bool IsSorted<T>(IEnumerable<T> items)
    {
        using IEnumerator<T> steps = items.GetEnumerator();
        if (!steps.MoveNext())
        {
            return true;
        }

        T previous = steps.Current;
        if (previous is double number && double.IsNaN(number))
        {
            return false;
        }

        while (steps.MoveNext())
        {
            if (!LessOrEqual(previous, steps.Current))
            {
                return false;
            }

            previous = steps.Current;
        }

        return true;
    }

    public static T[] Sort<T>(IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return [.. values.OrderBy(static value => value, Comparer<T>.Create(CompareForSort))];
    }

    public static AgniList<T> Sort<T>(AgniList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        T[] sorted = Sort(Enumerable.Range(0, checked((int)values.Length)).Select(values.ItemAt));
        var result = new AgniList<T>(sorted.Length);
        foreach (T item in sorted)
        {
            result.Add(item);
        }

        return result;
    }

    private static bool EqualLists(ImmutableList<object?> left, ImmutableList<object?> right, Func<object, object, bool>? equalData) =>
        left.Count == right.Count && left.Zip(right).All(pair => Equal(pair.First, pair.Second, equalData));

    private static int CompareForSort<T>(T left, T right)
    {
        bool leftNaN = left is double a && double.IsNaN(a);
        bool rightNaN = right is double b && double.IsNaN(b);
        if (leftNaN || rightNaN)
        {
            return leftNaN.CompareTo(rightNaN);
        }

        return Less(left, right) ? -1 : Less(right, left) ? 1 : 0;
    }
}
