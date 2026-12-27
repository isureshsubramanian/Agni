namespace Agni.Core;

public static class CoreValues
{
    public static bool Equal(object? left, object? right) => CoreMachine.EqualValues(left, right);

    public static IReadOnlyList<KeyValuePair<object, object?>>? MapEntries(object? value) => CoreMachine.MapEntries(value);

    public static object MapOf(IReadOnlyList<KeyValuePair<object, object?>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return CoreMachine.MakeMap(entries);
    }

    public static object SetOf(IReadOnlyList<object?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return CoreMachine.MakeSet(items);
    }

    public static IReadOnlyList<object?>? SetItems(object? value) => CoreMachine.SetItems(value);
}

internal sealed partial class CoreMachine
{
    internal static bool EqualValues(object? left, object? right) => Agni.Runtime.AgniOrder.Equal(left, right, EqualData);

    internal static IReadOnlyList<object?>? SetItems(object? value) => value is CoreSetValue set ? set.Items : null;

    internal static object MakeSet(IReadOnlyList<object?> items)
    {
        var members = System.Collections.Immutable.ImmutableHashSet<object>.Empty;
        var order = System.Collections.Immutable.ImmutableList<object?>.Empty;
        foreach (object? item in items)
        {
            if (!members.Contains(item!))
            {
                members = members.Add(item!);
                order = order.Add(item);
            }
        }

        return new CoreSetValue(order, members);
    }

    internal static IReadOnlyList<KeyValuePair<object, object?>>? MapEntries(object? value) =>
        value is CoreMapValue map ? [.. map.Keys.Select(key => new KeyValuePair<object, object?>(key!, map.Values[key!]))] : null;

    internal static object MakeMap(IReadOnlyList<KeyValuePair<object, object?>> entries)
    {
        var map = System.Collections.Immutable.ImmutableDictionary<object, object?>.Empty;
        var keys = System.Collections.Immutable.ImmutableList<object?>.Empty;
        foreach (KeyValuePair<object, object?> entry in entries)
        {
            if (!map.ContainsKey(entry.Key))
            {
                keys = keys.Add(entry.Key);
            }

            map = map.SetItem(entry.Key, entry.Value);
        }

        return new CoreMapValue(map, keys);
    }
}
