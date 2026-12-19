namespace Agni.Core;

public static class CoreValues
{
    public static IReadOnlyList<KeyValuePair<object, object?>>? MapEntries(object? value) => CoreMachine.MapEntries(value);

    public static object MapOf(IReadOnlyList<KeyValuePair<object, object?>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return CoreMachine.MakeMap(entries);
    }
}

internal sealed partial class CoreMachine
{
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
