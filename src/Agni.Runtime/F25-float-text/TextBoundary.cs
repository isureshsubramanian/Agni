using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

internal interface IAgniData;

internal interface ISettingsError : IAgniData;

public interface ITextBoundaryFields
{
    IReadOnlyList<object?> Fields { get; }

    object WithFields(object?[] fields);
}

public static class TextBoundary
{
    public static string RepairText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int first = text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF');
        if (first < 0)
        {
            return text;
        }

        char[]? repaired = null;
        for (int i = first; i < text.Length; i++)
        {
            char unit = text[i];
            if (char.IsHighSurrogate(unit) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(unit))
            {
                repaired ??= text.ToCharArray();
                repaired[i] = '\uFFFD';
            }
        }

        return repaired is null ? text : new string(repaired);
    }

    public static object? Repair(object? value) => Repair(value, null);

    public static object? RepairGiven(object? value, string function, string parameter, SourceLocation location) =>
        value is string text ? RepairText(text) : Repair(value, new GivenValue("the caller gave", parameter, function, location));

    public static object? TakeGiven(object? value, string function, string parameter, SourceLocation location) =>
        value is string text ? RepairText(text) : TakeBack(value, new GivenValue("the caller gave", parameter, function, location));

    public static object? RepairGivenBack(object? value, string giver, string what, SourceLocation location) =>
        value is string text ? RepairText(text) : TakeBack(value, new GivenValue(giver + " gave back", what, null, location));

    internal static string CrossingDetails(object value) =>
        (value is Delegate ? "a function value" : "a sequence (Seq)")
        + " cannot cross between Agni and .NET; in Agni 1.0 only plain data crosses: records, choices, lists, maps, sets, text, numbers, Byte, optional values and Result";

    internal static void RefuseCrossing(object value) => RefuseCrossing(value, null);

    private static void RefuseCrossing(object value, GivenValue? given) =>
        ProgramStop.Stop(StopKind.RequiresBroken, given?.Location ?? new SourceLocation("the .NET boundary", 0, 0),
            (given is null ? string.Empty : given.Giver + " " + given.Name + given.Tail + ": ") + CrossingDetails(value));

    private static object? TakeBack(object? value, GivenValue given)
    {
        object? copy = Handoff.CopyIn(value, () =>
        {
            Repair(value, given);
            given.StopCycle(string.Empty);
        });
        return Repair(copy, given);
    }

    private static object? Repair(object? value, GivenValue? given)
    {
        if (value is null)
        {
            given?.StopNull(string.Empty);
            return null;
        }

        if (value is string text)
        {
            return RepairText(text);
        }

        if (value is Delegate or ISequence)
        {
            RefuseCrossing(value, given);
            return null;
        }

        if (value is not (IAgniData or ITextBoundaryFields or ICollection or ImmutableList<object?>))
        {
            return value;
        }

        var nodes = new Dictionary<object, Node>(ReferenceEqualityComparer.Instance);
        var replacements = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        Walk(value, given, nodes, replacements);

        if (replacements.All(static entry => ReferenceEquals(entry.Key, entry.Value)))
        {
            return value;
        }

        var collections = new List<(Node Node, ICollection Copy)>();
        var parents = new Dictionary<object, List<object>>(ReferenceEqualityComparer.Instance);
        var remaining = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var ready = new Queue<object>();
        foreach ((object original, Node node) in nodes)
        {
            if (original is ICollection collection)
            {
                ICollection copy = collection.EmptyCopy();
                replacements.Add(original, copy);
                collections.Add((node, copy));
            }
        }

        foreach ((object original, Node node) in nodes)
        {
            if (replacements.ContainsKey(original))
            {
                continue;
            }

            int count = 0;
            foreach (object? item in node.Items)
            {
                if (item is null || replacements.ContainsKey(item))
                {
                    continue;
                }

                if (!parents.TryGetValue(item, out List<object>? users))
                {
                    users = [];
                    parents.Add(item, users);
                }

                users.Add(original);
                count++;
            }

            remaining.Add(original, count);
            if (count == 0)
            {
                ready.Enqueue(original);
            }
        }

        object? Replacement(object? item) => item is null ? null : replacements[item];

        while (ready.TryDequeue(out object? original))
        {
            Node node = nodes[original];
            object?[] fields = [.. node.Items.Select(Replacement)];
            replacements.Add(original, fields.Where((field, index) => !ReferenceEquals(field, node.Items[index])).Any()
                ? node.Rebuild!(fields)
                : original);
            if (parents.TryGetValue(original, out List<object>? users))
            {
                foreach (object user in users)
                {
                    if (--remaining[user] == 0)
                    {
                        ready.Enqueue(user);
                    }
                }
            }
        }

        foreach ((Node node, ICollection copy) in collections)
        {
            copy.Fill([.. node.Items.Select(Replacement)]);
            if (copy is IKeyedItems or IMemberItems && copy.BoundaryItems().Length != node.Items.Count)
            {
                string kind = copy is IKeyedItems ? "a map with two keys" : "a set with two items";
                if (given is not null)
                {
                    given.StopSame(kind);
                }

                ProgramStop.Stop(StopKind.RequiresBroken, default, kind + " that are the same Text after repairing lone surrogates");
            }
        }

        return replacements[value];
    }

    private static void Walk(object value, GivenValue? given, Dictionary<object, Node> nodes, Dictionary<object, object> replacements)
    {
        var steps = new List<(int Parent, object Owner, int Index)>();
        var open = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<(object? Value, int Step, bool Close)>();
        waiting.Push((value, -1, false));
        while (waiting.TryPop(out (object? Value, int Step, bool Close) entry))
        {
            if (entry.Close)
            {
                open.Remove(entry.Value!);
                continue;
            }

            if (entry.Value is not { } current)
            {
                given!.StopNull(PathOf(steps, entry.Step, nodes));
                continue;
            }

            if (nodes.ContainsKey(current) || replacements.ContainsKey(current))
            {
                if (given is not null && open.Contains(current))
                {
                    given.StopCycle(PathOf(steps, entry.Step, nodes));
                }

                continue;
            }

            Node? node = given is not null && !MayHoldReferences(current) ? null : Describe(current);
            if (node is null)
            {
                if (current is Delegate or ISequence)
                {
                    RefuseCrossing(current, given?.ForPath(PathOf(steps, entry.Step, nodes)));
                }

                replacements.Add(current, current is string leaf ? RepairText(leaf) : current);
                continue;
            }

            nodes.Add(current, node);
            if (given is not null)
            {
                open.Add(current);
                waiting.Push((current, entry.Step, true));
            }

            for (int i = node.Items.Count - 1; i >= 0; i--)
            {
                object? item = node.Items[i];
                if (given is null)
                {
                    if (item is not null)
                    {
                        waiting.Push((item, -1, false));
                    }

                    continue;
                }

                switch (item)
                {
                    case string leaf:
                        replacements.TryAdd(leaf, RepairText(leaf));
                        continue;
                    case ValueType:
                        replacements.TryAdd(item, item);
                        continue;
                    case Delegate or ISequence:
                        RefuseCrossing(item, given.ForPath(PathOf(steps, entry.Step, nodes) + Segment(current, i, node.Items)));
                        continue;
                    default:
                        break;
                }

                steps.Add((entry.Step, current, i));
                waiting.Push((item, steps.Count - 1, false));
            }
        }
    }

    private static bool MayHoldReferences(object value) => value switch
    {
        IAgniData data => ValueText.ShapeOf(data.GetType()).HoldsReferences,
        ICollection collection => collection.MayHoldReferences,
        _ => true,
    };

    private static string PathOf(List<(int Parent, object Owner, int Index)> steps, int last, Dictionary<object, Node> nodes)
    {
        var parts = new List<string>();
        for (int at = last; at >= 0; at = steps[at].Parent)
        {
            var step = steps[at];
            parts.Add(Segment(step.Owner, step.Index, nodes[step.Owner].Items));
        }

        parts.Reverse();
        return string.Concat(parts);
    }

    private static string Segment(object owner, int index, IReadOnlyList<object?> items)
    {
        string number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        switch (owner)
        {
            case IAgniData data:
            {
                ValueText.Shape shape = ValueText.ShapeOf(data.GetType());
                return "." + shape.Names[index];
            }

            case ICollection:
            {
                Type definition = owner.GetType().GetGenericTypeDefinition();
                if (definition == typeof(AgniSet<>))
                {
                    return ".items[" + number(index) + "]";
                }

                if (definition != typeof(AgniMap<,>))
                {
                    return "[" + number(index) + "]";
                }

                if (index % 2 == 0)
                {
                    return ".keys[" + number(index / 2) + "]";
                }

                object? key = items[index - 1];
                return key is string or long ? "[" + ValueText.Write(key, quoteText: true) + "]" : ".values[" + number(index / 2) + "]";
            }

            default:
                return "[" + number(index) + "]";
        }
    }

    private sealed class GivenValue(string giver, string name, string? function, SourceLocation location)
    {
        public const int LongestPath = 160;

        public SourceLocation Location => location;

        public string Giver => giver;

        public string Name => name;

        public GivenValue ForPath(string path) => new(giver, name + Cut(path), function, location);

        public void StopSame(string kind) =>
            ProgramStop.Stop(StopKind.RequiresBroken, location, giver + " " + kind + " that are the same Text after repairing lone surrogates for " + name + Tail);

        public GivenValue ForItem(long index) =>
            new(giver, name + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]", function, location);

        public string Tail => function is null ? string.Empty : " of " + function;

        public void StopNull(string path) =>
            ProgramStop.Stop(StopKind.RequiresBroken, location, giver + " null for " + name + Cut(path) + Tail);

        public void StopCycle(string path) =>
            ProgramStop.Stop(StopKind.RequiresBroken, location, giver + " a value that contains itself for " + name + Cut(path) + Tail);

        private static string Cut(string path)
        {
            if (path.Length <= LongestPath)
            {
                return path;
            }

            int head = LongestPath / 2;
            int tail = path.Length - LongestPath / 2;
            if (char.IsHighSurrogate(path[head - 1]))
            {
                head--;
            }

            if (char.IsLowSurrogate(path[tail]))
            {
                tail++;
            }

            return path[..head] + "..." + path[tail..];
        }
    }

    internal interface IKeyedItems
    {
        bool TryValue(object key, out object? value);
    }

    internal interface IMemberItems
    {
        bool Has(object? item);
    }

    internal interface ICollection
    {
        bool MayHoldReferences { get; }

        bool MayHoldParts { get; }

        ICollection CloneFlat();

        object?[] BoundaryItems();

        ICollection EmptyCopy();

        void Fill(object?[] items);
    }

    internal sealed record Node(IReadOnlyList<object?> Items, Func<object?[], object>? Rebuild);

    internal static Node? Describe(object value)
    {
        if (value is ICollection collection)
        {
            return new Node(collection.BoundaryItems(), null);
        }

        if (value is ITextBoundaryFields fields)
        {
            return new Node(fields.Fields, fields.WithFields);
        }

        if (value is ImmutableList<object?> list)
        {
            return new Node(list, static items => ImmutableList.CreateRange(items));
        }

        if (value is not IAgniData)
        {
            return null;
        }

        ValueText.Shape shape = ValueText.ShapeOf(value.GetType());
        ConstructorInfo constructor = shape.Constructor!;
        return new Node([.. shape.Fields.Select(field => field(value))], fields => constructor.Invoke(fields));
    }
}
