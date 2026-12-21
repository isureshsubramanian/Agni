namespace Agni.Emit;

internal static class CallCycles
{
    public static IReadOnlySet<string> Find(IReadOnlyDictionary<string, List<string>> edges)
    {
        var inCycle = new HashSet<string>(StringComparer.Ordinal);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        foreach (string root in edges.Keys)
        {
            if (order.ContainsKey(root))
            {
                continue;
            }

            var walk = new Stack<(string Name, int Next)>();
            Open(root);
            walk.Push((root, 0));
            while (walk.Count > 0)
            {
                (string name, int next) = walk.Pop();
                List<string> targets = edges[name];
                if (next < targets.Count)
                {
                    walk.Push((name, next + 1));
                    string target = targets[next];
                    if (!order.TryGetValue(target, out int seen))
                    {
                        Open(target);
                        walk.Push((target, 0));
                    }
                    else if (onStack.Contains(target))
                    {
                        low[name] = Math.Min(low[name], seen);
                    }

                    continue;
                }

                if (walk.Count > 0)
                {
                    string parent = walk.Peek().Name;
                    low[parent] = Math.Min(low[parent], low[name]);
                }

                if (low[name] != order[name])
                {
                    continue;
                }

                var group = new List<string>();
                string member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    group.Add(member);
                }
                while (!string.Equals(member, name, StringComparison.Ordinal));

                if (group.Count > 1 || targets.Contains(name, StringComparer.Ordinal))
                {
                    inCycle.UnionWith(group);
                }
            }
        }

        return inCycle;

        void Open(string name)
        {
            order[name] = order.Count;
            low[name] = order[name];
            stack.Push(name);
            onStack.Add(name);
        }
    }
}
