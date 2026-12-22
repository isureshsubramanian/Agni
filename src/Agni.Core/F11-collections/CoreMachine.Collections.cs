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
            case CoreOperation.HashItem:
                return ItemCounts.HashItem(a[0]);
            case CoreOperation.CombineItemHashes:
                return ItemCounts.CombineItemHashes((long)a[0]!, (long)a[1]!);
            case CoreOperation.ListIsSorted:
                return AgniOrder.IsSorted((ImmutableList<object?>)a[0]!);
            case CoreOperation.ListSameItemsGeneric:
                return ItemCounts.Same((ImmutableList<object?>)a[0]!, (ImmutableList<object?>)a[1]!,
                    AgniOrder.EqualityHash, (left, right) => AgniOrder.Equal(left, right, EqualData));
            case CoreOperation.ListSameItems:
                var hash = (CoreClosure)a[2]!;
                var equal = (CoreClosure)a[3]!;
                return ItemCounts.Same(
                    (ImmutableList<object?>)a[0]!,
                    (ImmutableList<object?>)a[1]!,
                    value => (long)Invoke(hash.Function, [value])!,
                    (left, right) => (bool)Invoke(equal.Function, [left, right])!);
            case CoreOperation.ListMake:
                CheckListSize(a.Length, at);
                return ImmutableList.CreateRange(a);
            case CoreOperation.ListLength:
                return (long)((ImmutableList<object?>)a[0]!).Count;
            case CoreOperation.ListGet:
                var list = (ImmutableList<object?>)a[0]!;
                long index = (long)a[1]!;
                return index >= 0 && index < list.Count
                    ? list[(int)index]
                    : throw Stop(StopKind.IndexOutOfRange, at, CheckedAccess.ListOf(list.Count) + " with index " + AgniText.OfInt(index));
            case CoreOperation.ListSlice:
                var whole = (ImmutableList<object?>)a[0]!;
                long start = (long)a[1]!;
                long end = (long)a[2]!;
                return CheckedSlice.Fits(start, end, whole.Count)
                    ? whole.GetRange((int)start, (int)(end - start))
                    : throw Stop(StopKind.IndexOutOfRange, at, CheckedSlice.Details(start, end, whole.Count));
            case CoreOperation.ListPush:
                var grown = (ImmutableList<object?>)a[0]!;
                CheckListSize((long)grown.Count + 1, at);
                return grown.Add(a[1]);
            case CoreOperation.MapMake:
                var map = CoreMapValue.Empty;
                for (int i = 0; i < a.Length; i += 2)
                {
                    map = map.Set(a[i]!, a[i + 1]);
                }

                return map;
            case CoreOperation.MapLength:
                return (long)((CoreMapValue)a[0]!).Values.Count;
            case CoreOperation.MapContains:
                return ((CoreMapValue)a[0]!).Values.ContainsKey(a[1]!);
            case CoreOperation.MapValue:
                return ((CoreMapValue)a[0]!).Values[a[1]!];
            case CoreOperation.SetAdd:
            case CoreOperation.SetRemove:
                var set = (CoreSetValue)a[0]!;
                bool add = primitive.Operation == CoreOperation.SetAdd;
                return add
                    ? set.Members.Contains(a[1]!) ? set : new CoreSetValue(set.Items.Add(a[1]), set.Members.Add(a[1]!))
                    : new CoreSetValue(set.Items.Remove(a[1]), set.Members.Remove(a[1]!));
            case CoreOperation.MapGet:
                return ((CoreMapValue)a[0]!).Values.TryGetValue(a[1]!, out object? found)
                    ? new CoreDataValue(primitive.Type.Name, BuiltInTypes.Some, [found])
                    : new CoreDataValue(primitive.Type.Name, BuiltInTypes.None, []);
            case CoreOperation.MapSet:
                return ((CoreMapValue)a[0]!).Set(a[1]!, a[2]);
            case CoreOperation.MapKeys:
                return ((CoreMapValue)a[0]!).Keys;
            case CoreOperation.ListTryGet:
                var options = (ImmutableList<object?>)a[0]!;
                long at2 = (long)a[1]!;
                return at2 >= 0 && at2 < options.Count
                    ? new CoreDataValue(primitive.Type.Name, BuiltInTypes.Some, [options[(int)at2]])
                    : new CoreDataValue(primitive.Type.Name, BuiltInTypes.None, []);
            case CoreOperation.ListSet:
                var changed = (ImmutableList<object?>)a[0]!;
                long place = (long)a[1]!;
                return place >= 0 && place < changed.Count
                    ? changed.SetItem((int)place, a[2])
                    : throw Stop(StopKind.IndexOutOfRange, at, CheckedAccess.ListOf(changed.Count) + " with index " + AgniText.OfInt(place));
            case CoreOperation.SetMake:
                var members = ImmutableHashSet<object>.Empty;
                var order = ImmutableList<object?>.Empty;
                foreach (object? item in (ImmutableList<object?>)a[0]!)
                {
                    if (!members.Contains(item!))
                    {
                        members = members.Add(item!);
                        order = order.Add(item);
                    }
                }

                return new CoreSetValue(order, members);
            case CoreOperation.SetLength:
                return (long)((CoreSetValue)a[0]!).Items.Count;
            case CoreOperation.SetContains:
                return ((CoreSetValue)a[0]!).Members.Contains(a[1]!);
            case CoreOperation.SetItems:
                return ((CoreSetValue)a[0]!).Items;
            case CoreOperation.CaptureMake:
                return a;
            case CoreOperation.CaptureGet:
                return ((object?[])a[0]!)[(int)(long)a[1]!];
            case CoreOperation.CallValue:
                if (a[0] is Delegate callback)
                {
                    return callback.DynamicInvoke(a[1..]);
                }

                var closure = (CoreClosure)a[0]!;
                object?[] arguments = closure.Captures is null ? a[1..] : [closure.Captures, .. a[1..]];
                return Invoke(closure.Function, arguments);
            default:
                throw new NotSupportedException($"Unknown core operation {primitive.Operation}.");
        }
    }

    private void CheckListSize(long count, TextSpan at)
    {
        if (count > SizeLimit.LargestCollection)
        {
            throw Stop(StopKind.TooLarge, at, SizeLimit.Details("list", "items", SizeLimit.LargestCollection));
        }
    }

    private sealed record CoreMapValue(ImmutableDictionary<object, object?> Values, ImmutableList<object?> Keys) : ITextBoundaryFields
    {
        IReadOnlyList<object?> ITextBoundaryFields.Fields =>
            [.. Keys.SelectMany(key => new[] { key, Values[key!] })];

        object ITextBoundaryFields.WithFields(object?[] fields)
        {
            CoreMapValue result = Empty;
            for (int i = 0; i < fields.Length; i += 2)
            {
                result = result.Set(fields[i]!, fields[i + 1]);
            }

            return result;
        }


        public static CoreMapValue Empty { get; } = new(ImmutableDictionary<object, object?>.Empty, ImmutableList<object?>.Empty);

        public CoreMapValue Set(object key, object? value) =>
            new(Values.SetItem(key, value), Values.ContainsKey(key) ? Keys : Keys.Add(key));
    }

    private sealed record CoreSetValue(ImmutableList<object?> Items, ImmutableHashSet<object> Members) : ITextBoundaryFields
    {
        IReadOnlyList<object?> ITextBoundaryFields.Fields => Items;

        object ITextBoundaryFields.WithFields(object?[] fields)
        {
            ImmutableList<object?> ordered = ImmutableList.CreateRange(fields.Distinct());
            return new CoreSetValue(ordered, ordered.Select(static item => item!).ToImmutableHashSet());
        }
    }

    private sealed record CoreClosure(CoreFunction Function, object?[]? Captures);
}
