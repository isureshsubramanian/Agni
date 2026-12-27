namespace Agni.Runtime;

public static class Handoff
{
    public static object? Copy(object? value) => NeedsCopy(value) ? CopyGraph(value!, true, null) : value;

    internal static object? CopyIn(object? value, Action containsItself) =>
        value is not (null or Delegate or ISequence) && NeedsCopy(value) ? CopyGraph(value!, false, containsItself) : value;

    internal static bool MayHoldParts(Type type) => !type.IsValueType && type != typeof(string);

    internal static bool NeedsCopy(object? value) => value switch
    {
        TextBoundary.IMemberItems => false,
        TextBoundary.ICollection or Delegate => true,
        ISequence => true,
        IAgniData data => ValueText.ShapeOf(data) is { } shape && (shape.HoldsReferences || shape.Writable),
        _ => false,
    };

    private static object CopyGraph(object root, bool outgoing, Action? containsItself)
    {
        var copier = new Copier(outgoing, containsItself);
        copier.Visit(root);
        return copier.Run(root);
    }

    private sealed class Copier(bool outgoing, Action? containsItself)
    {
        private readonly Dictionary<object, object> _done = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<object> _open = new(ReferenceEqualityComparer.Instance);
        private readonly Stack<(object Value, object?[]? Parts)> _pending = new();
        private Type? _lastType;
        private ValueText.Shape? _lastShape;

        public object Run(object root)
        {
            while (_pending.TryPop(out (object Value, object?[]? Parts) entry))
            {
                object current = entry.Value;
                if (entry.Parts is { } parts)
                {
                    _open.Remove(current);
                    _done[current] = Build(current, parts);
                    continue;
                }

                if (_done.ContainsKey(current))
                {
                    continue;
                }

                if (!_open.Add(current))
                {
                    containsItself?.Invoke();
                    throw new InvalidOperationException("This value contains itself, so it cannot be copied.");
                }

                object?[] children = current is TextBoundary.ICollection collection ? collection.BoundaryItems() : ShapeFor(current).Read(current);
                _pending.Push((current, children));
                foreach (object? child in children)
                {
                    Visit(child);
                }
            }

            return _done.TryGetValue(root, out object? copy) ? copy : root;
        }

        public void Visit(object? value)
        {
            switch (value)
            {
                case null or string or TextBoundary.IMemberItems:
                    return;
                case ISequence or Delegate when !outgoing:
                    return;
                case ISequence or Delegate:
                    TextBoundary.RefuseCrossing(value);
                    return;
                case TextBoundary.ICollection { MayHoldParts: false } flat:
                    if (!_done.ContainsKey(value))
                    {
                        _done.Add(value, flat.CloneFlat());
                    }

                    return;
                case TextBoundary.ICollection:
                    break;
                case IAgniData:
                    ValueText.Shape shape = ShapeFor(value);
                    if (!shape.HoldsReferences && !shape.Writable)
                    {
                        return;
                    }

                    break;
                default:
                    return;
            }

            if (!_done.ContainsKey(value))
            {
                _pending.Push((value, null));
            }
        }

        private ValueText.Shape ShapeFor(object value)
        {
            Type type = value.GetType();
            if (type != _lastType)
            {
                _lastType = type;
                _lastShape = ValueText.ShapeOf((IAgniData)value);
            }

            return _lastShape!;
        }

        private object Build(object original, object?[] parts)
        {
            bool changed = false;
            for (int i = 0; i < parts.Length; i++)
            {
                object? part = parts[i];
                if (part is not null && _done.TryGetValue(part, out object? made))
                {
                    changed |= !ReferenceEquals(made, part);
                    parts[i] = made;
                }
            }

            if (original is TextBoundary.ICollection collection)
            {
                TextBoundary.ICollection copy = collection.EmptyCopy();
                copy.Fill(parts);
                return copy;
            }

            ValueText.Shape shape = ShapeFor(original);
            return changed || shape.Writable ? shape.Make(parts) : original;
        }
    }
}

internal interface ISequence;
