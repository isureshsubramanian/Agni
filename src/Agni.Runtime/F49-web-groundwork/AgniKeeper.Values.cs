using System.Collections.Concurrent;
using System.Reflection;

namespace Agni.Runtime;

public abstract partial class AgniKeeper
{
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> s_fields = new();

    internal object?[] Values()
    {
        FieldInfo[] fields = Fields();
        var values = new object?[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            values[i] = CollectionSharing.Share(fields[i].GetValue(this));
        }

        return values;
    }

    internal void PutBack(object?[] values)
    {
        FieldInfo[] fields = Fields();
        for (int i = 0; i < fields.Length; i++)
        {
            fields[i].SetValue(this, values[i]);
        }
    }

    private FieldInfo[] Fields() => s_fields.GetOrAdd(GetType(), static type =>
        type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
}
