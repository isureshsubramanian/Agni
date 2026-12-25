using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class OpenTransactions
{
    private static readonly object s_outside = new();

    private static readonly ConditionalWeakTable<object, List<Func<bool>>> s_open = [];

    private static readonly AsyncLocal<Item?> s_item = new();

    public static void Add(Func<bool> stillOpen)
    {
        ArgumentNullException.ThrowIfNull(stillOpen);
        List<Func<bool>> open = s_open.GetValue(Now()?.Key ?? Whole(), static _ => []);
        lock (open)
        {
            open.RemoveAll(static check => !check());
            open.Add(stillOpen);
        }
    }

    public static bool Any()
    {
        for (Item? item = Now(); item is not null; item = item.Outer)
        {
            if (Any(item.Key))
            {
                return true;
            }
        }

        return Any(Whole());
    }

    internal static void EnterParallelItem() => s_item.Value = new Item(Whole(), Now());

    private static bool Any(object key)
    {
        if (!s_open.TryGetValue(key, out List<Func<bool>>? open))
        {
            return false;
        }

        lock (open)
        {
            open.RemoveAll(static check => !check());
            return open.Count > 0;
        }
    }

    private static object Whole() => (object?)ContainedWork.Current ?? s_outside;

    private static Item? Now() => s_item.Value is { } item && ReferenceEquals(item.Whole, Whole()) ? item : null;

    private sealed class Item(object whole, Item? outer)
    {
        internal object Whole { get; } = whole;

        internal Item? Outer { get; } = outer;

        internal object Key { get; } = new();
    }
}
