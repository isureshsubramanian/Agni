using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;

namespace Agni.Runtime;

public interface IAgniData;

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

    public static object? Repair(object? value)
    {
        if (value is string text)
        {
            return RepairText(text);
        }

        if (value is Delegate callback)
        {
            return Wrap(callback);
        }

        if (value is not (IAgniData or ITextBoundaryFields or ICollection or ImmutableList<object?>))
        {
            return value;
        }

        var nodes = new Dictionary<object, Node>(ReferenceEqualityComparer.Instance);
        var replacements = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<object>();
        waiting.Push(value);
        while (waiting.TryPop(out object? current))
        {
            if (nodes.ContainsKey(current) || replacements.ContainsKey(current))
            {
                continue;
            }

            Node? node = Describe(current);
            if (node is null)
            {
                replacements.Add(current, current switch
                {
                    string leaf => RepairText(leaf),
                    Delegate function => Wrap(function),
                    _ => current,
                });
                continue;
            }

            nodes.Add(current, node);
            foreach (object? item in node.Items)
            {
                if (item is not null)
                {
                    waiting.Push(item);
                }
            }
        }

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
        }

        return replacements[value];
    }

    internal interface ICollection
    {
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

        Type type = value.GetType();
        ConstructorInfo constructor = type.GetConstructors().Single();
        return new Node([.. constructor.GetParameters().Select(parameter => ReadField(value, type, parameter.Name!))],
            fields => constructor.Invoke(fields));
    }

    private static object? ReadField(object value, Type type, string name) =>
        type.GetField(name) is { } field
            ? field.GetValue(value)
            : type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!.GetValue(value);

    private static Delegate Wrap(Delegate callback)
    {
        Type type = callback.GetType();
        MethodInfo invoke = type.GetMethod("Invoke")!;
        Type result = invoke.ReturnType;
        if (result == typeof(void) || result.IsValueType)
        {
            return callback;
        }

        ParameterExpression[] parameters = [.. invoke.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name))];
        InvocationExpression call = Expression.Invoke(Expression.Constant(callback), parameters);
        MethodCallExpression repair = Expression.Call(typeof(TextBoundary), nameof(Repair), null, Expression.Convert(call, typeof(object)));
        return Expression.Lambda(type, Expression.Convert(repair, result), parameters).Compile();
    }
}
