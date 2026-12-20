namespace Agni.Kernel.Second;

internal static class Matching
{
    private sealed record Binding(string Name, Binding? Parent)
    {
        internal bool Contains(string name)
        {
            for (Binding? current = this; current is not null; current = current.Parent)
            {
                if (current.Name == name)
                {
                    return true;
                }
            }
            return false;
        }
        internal int Position(string name)
        {
            int position = 0;
            for (Binding? current = this; current is not null; current = current.Parent)
            {
                if (current.Name == name)
                {
                    return position;
                }
                position++;
            }
            return -1;
        }
        internal bool Overlaps(HashSet<string> names)
        {
            for (Binding? current = this; current is not null; current = current.Parent)
            {
                if (names.Contains(current.Name))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal static bool Instance(Node body, Node result, string variable, Node term) =>
        Walk(body, result, variable, null, term, false);

    internal static bool Replacement(Node body, Node result, Node source, Node target) =>
        Walk(body, result, null, source, target, false);

    internal static bool Alpha(Node left, Node right) => Walk(left, right, null, null, null, true);

    private static bool Walk(Node left, Node right, string? variable, Node? source, Node? target, bool alpha)
    {
        HashSet<string> names = target?.Names() ?? new HashSet<string>(StringComparer.Ordinal);
        if (source is not null)
        {
            names.UnionWith(source.Names());
        }
        Stack<(Node Left, Node Right, Binding? LeftBound, Binding? RightBound)> pending = new();
        pending.Push((left, right, null, null));
        while (pending.TryPop(out var pair))
        {
            Node p = pair.Left;
            Node q = pair.Right;
            Binding? bound = pair.LeftBound;
            Binding? otherBound = pair.RightBound;
            if (variable is not null && p.Term && p.Kind == "name" && p.Name == variable &&
                !(bound?.Contains(variable) ?? false))
            {
                if ((bound?.Overlaps(names) ?? false) || target is null || !Node.Identical(q, target))
                {
                    return false;
                }
                continue;
            }
            if (source is not null && target is not null && p.Term &&
                !(bound?.Overlaps(names) ?? false) && Node.Identical(p, source) && Node.Identical(q, target))
            {
                continue;
            }
            if (alpha && p.Term && q.Term && p.Kind == "name" && q.Kind == "name")
            {
                int a = bound?.Position(p.Name) ?? -1;
                int b = otherBound?.Position(q.Name) ?? -1;
                if (a != b || (a == -1 && p.Name != q.Name))
                {
                    return false;
                }
                continue;
            }
            if (alpha && p.Kind is "forall" or "exists")
            {
                if (q.Kind != p.Kind)
                {
                    return false;
                }
            }
            else if (!Node.SameHead(p, q))
            {
                return false;
            }
            if (p.Kind is "forall" or "exists")
            {
                bound = new Binding(p.Name, bound);
                otherBound = new Binding(q.Name, otherBound);
            }
            for (int i = 0; i < p.Children.Length; i++)
            {
                pending.Push((p.Children[i], q.Children[i], bound, otherBound));
            }
        }
        return true;
    }
}
