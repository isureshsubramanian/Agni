using System.Collections.Immutable;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? ApplyCollection(CorePrimitive primitive, object?[] a)
    {
        TextSpan at = primitive.Span;
        switch (primitive.Operation)
        {
            case CoreOperation.ListMake:
                return ImmutableList.CreateRange(a);
            case CoreOperation.ListLength:
                return (long)((ImmutableList<object?>)a[0]!).Count;
            case CoreOperation.ListGet:
                var list = (ImmutableList<object?>)a[0]!;
                long index = (long)a[1]!;
                return index >= 0 && index < list.Count
                    ? list[(int)index]
                    : throw Stop(StopKind.IndexOutOfRange, at, "a list of " + AgniText.OfInt(list.Count) + " items with index " + AgniText.OfInt(index));
            case CoreOperation.ListSlice:
                var whole = (ImmutableList<object?>)a[0]!;
                long start = (long)a[1]!;
                long end = (long)a[2]!;
                return CheckedSlice.Fits(start, end, whole.Count)
                    ? whole.GetRange((int)start, (int)(end - start))
                    : throw Stop(StopKind.IndexOutOfRange, at, CheckedSlice.Details(start, end, whole.Count));
            case CoreOperation.ListPush:
                return ((ImmutableList<object?>)a[0]!).Add(a[1]);
            case CoreOperation.MapMake:
                var map = ImmutableDictionary<object, object?>.Empty;
                for (int i = 0; i < a.Length; i += 2)
                {
                    map = map.SetItem(a[i]!, a[i + 1]);
                }

                return new CoreMapValue(map);
            case CoreOperation.MapLength:
                return (long)((CoreMapValue)a[0]!).Values.Count;
            case CoreOperation.MapContains:
                return ((CoreMapValue)a[0]!).Values.ContainsKey(a[1]!);
            case CoreOperation.MapGet:
                CoreType option = primitive.Type;
                return ((CoreMapValue)a[0]!).Values.TryGetValue(a[1]!, out object? found)
                    ? new CoreDataValue(option.Name, BuiltInTypes.Some, [found])
                    : new CoreDataValue(option.Name, BuiltInTypes.None, []);
            case CoreOperation.MapSet:
                return new CoreMapValue(((CoreMapValue)a[0]!).Values.SetItem(a[1]!, a[2]));
            default:
                throw new NotSupportedException($"Unknown core operation {primitive.Operation}.");
        }
    }

    private sealed record CoreMapValue(ImmutableDictionary<object, object?> Values);
}
