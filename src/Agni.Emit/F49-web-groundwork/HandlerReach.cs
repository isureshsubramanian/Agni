using Agni.Core;

namespace Agni.Emit;

internal static class HandlerReach
{
    public static IReadOnlySet<string> From(CoreProgram program)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        if (program.Handlers.Count == 0)
        {
            return reached;
        }

        IReadOnlyDictionary<string, List<string>> next = CheckedReach.Edges(program);
        var waiting = new Stack<string>(program.Handlers);
        while (waiting.TryPop(out string? name))
        {
            if (!reached.Add(name) || !next.TryGetValue(name, out List<string>? targets))
            {
                continue;
            }

            foreach (string target in targets)
            {
                waiting.Push(target);
            }
        }

        return reached;
    }
}
