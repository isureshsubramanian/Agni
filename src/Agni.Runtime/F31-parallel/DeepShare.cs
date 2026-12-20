namespace Agni.Runtime;

public static class DeepShare
{
    public static T Mark<T>(T value)
    {
        if (!CanHoldCollections(value))
        {
            return value;
        }

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>();
        pending.Push(value!);
        while (pending.TryPop(out object? current))
        {
            if (!current.GetType().IsValueType && !visited.Add(current))
            {
                continue;
            }

            if (current is ISharedValue shared)
            {
                shared.MarkShared();
                shared.EnqueueChildren(pending);
            }

            if (current is ISharedParts parts)
            {
                EnqueueArray(parts.SharedParts(), pending);
            }
            else if (current is object?[] items)
            {
                EnqueueArray(items, pending);
            }
            else if (current is Delegate { Target: { } target } && CanHoldCollections(target))
            {
                pending.Push(target);
            }
        }

        return value;
    }

    internal static bool CanHoldCollections<TItem>(TItem item) =>
        item is ISharedValue or ISharedParts or object?[] or Delegate;

    private static void EnqueueArray(object?[]? items, Stack<object> pending)
    {
        if (items is null)
        {
            return;
        }

        for (int i = 0; i < items.Length; i++)
        {
            if (CanHoldCollections(items[i]))
            {
                pending.Push(items[i]!);
            }
        }
    }
}
