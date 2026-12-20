namespace Agni.Runtime;

public sealed class VisitedValues
{
    private readonly Dictionary<long, HashSet<object>> _seen = [];

    public static VisitedValues Ensure(VisitedValues? seen) => seen ?? new VisitedValues();

    public bool First(long kind, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!_seen.TryGetValue(kind, out HashSet<object>? objects))
        {
            objects = new HashSet<object>(ReferenceEqualityComparer.Instance);
            _seen.Add(kind, objects);
        }

        return objects.Add(value);
    }
}
