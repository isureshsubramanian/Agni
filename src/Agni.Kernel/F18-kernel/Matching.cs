namespace Agni.Kernel;

internal static class Matching
{
    public static bool Instance(Node body, Node result, string variable, Node term)
    {
        HashSet<string> termNames = term.Names;
        return Instance(body, result, variable, term, termNames, [], 0);
    }

    public static bool Replaced(Node before, Node after, Node from, Node to)
    {
        return Replaced(before, after, from, to, [], 0);
    }

    public static bool Alpha(Node left, Node right) => Alpha(left, right, [], [], 0);

    private static bool Instance(Node p, Node q, string variable, Node term, HashSet<string> termNames, List<string> bound, int depth)
    {
        Tree.Guard(depth);
        if (p.Kind == Kind.Name && string.Equals(p.Head, variable, StringComparison.Ordinal) && !bound.Contains(variable))
        {
            foreach (string binder in bound)
            {
                Refusal.Unless(
                    !termNames.Contains(binder),
                    $"filling in '{variable}' would put '{binder}' under a binder of the same name (variable capture); rename that binder first with alpha");
            }

            return Tree.Same(q, term);
        }

        if (!p.SameShape(q))
        {
            return false;
        }

        if (p.IsBinder)
        {
            bound.Add(p.Head);
        }

        bool same = true;
        for (int i = 0; i < p.Args.Count && same; i++)
        {
            same = Instance(p.Args[i], q.Args[i], variable, term, termNames, bound, depth + 1);
        }

        if (p.IsBinder)
        {
            bound.RemoveAt(bound.Count - 1);
        }

        return same;
    }

    private static bool Replaced(Node p, Node q, Node from, Node to, List<string> bound, int depth)
    {
        Tree.Guard(depth);
        if (p.IsTerm
            && Tree.Same(p, from)
            && Tree.Same(q, to)
            && !bound.Exists(b => from.Names.Contains(b) || to.Names.Contains(b)))
        {
            return true;
        }

        if (!p.SameShape(q))
        {
            return false;
        }

        if (p.IsBinder)
        {
            bound.Add(p.Head);
        }

        bool same = true;
        for (int i = 0; i < p.Args.Count && same; i++)
        {
            same = Replaced(p.Args[i], q.Args[i], from, to, bound, depth + 1);
        }

        if (p.IsBinder)
        {
            bound.RemoveAt(bound.Count - 1);
        }

        return same;
    }

    private static bool Alpha(Node p, Node q, List<string> leftBound, List<string> rightBound, int depth)
    {
        Tree.Guard(depth);
        if (p.Kind == Kind.Name && q.Kind == Kind.Name)
        {
            int left = leftBound.LastIndexOf(p.Head);
            int right = rightBound.LastIndexOf(q.Head);
            return left == right && (left >= 0 || string.Equals(p.Head, q.Head, StringComparison.Ordinal));
        }

        if (p.IsBinder)
        {
            if (p.Kind != q.Kind)
            {
                return false;
            }

            leftBound.Add(p.Head);
            rightBound.Add(q.Head);
            bool body = Alpha(p.A, q.A, leftBound, rightBound, depth + 1);
            leftBound.RemoveAt(leftBound.Count - 1);
            rightBound.RemoveAt(rightBound.Count - 1);
            return body;
        }

        if (!p.SameShape(q))
        {
            return false;
        }

        for (int i = 0; i < p.Args.Count; i++)
        {
            if (!Alpha(p.Args[i], q.Args[i], leftBound, rightBound, depth + 1))
            {
                return false;
            }
        }

        return true;
    }
}
