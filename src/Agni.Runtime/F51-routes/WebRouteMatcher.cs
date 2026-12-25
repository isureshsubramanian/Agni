namespace Agni.Runtime;

public sealed class WebRouteMatcher
{
    private const string Head = "HEAD";

    private const string Get = "GET";

    private static readonly string[] MethodOrder = [Get, Head, "POST", "PUT", "DELETE"];

    private readonly WebRouteNode _root = new();

    private readonly int _deepest;

    public WebRouteMatcher(IEnumerable<WebRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        foreach (WebRoute route in routes)
        {
            WebRouteNode node = _root;
            foreach (WebPiece piece in route.Pieces)
            {
                if (piece.IsValue)
                {
                    node = node.Value ??= new WebRouteNode();
                }
                else if (!node.Fixed.TryGetValue(piece.Text, out WebRouteNode? next))
                {
                    next = new WebRouteNode();
                    node.Fixed.Add(piece.Text, next);
                    node = next;
                }
                else
                {
                    node = next;
                }
            }

            if (!node.Routes.TryAdd(route.Method, route))
            {
                throw new ArgumentException("Two routes answer " + route.Method + " " + route.Address + ".", nameof(routes));
            }

            _deepest = Math.Max(_deepest, route.Pieces.Count);
        }
    }

    public WebMatch Match(string method, string path)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(path);
        int end = path.IndexOf('?', StringComparison.Ordinal);
        end = end < 0 ? path.Length : end;
        if (end == 0 || path[0] != '/')
        {
            return WebMatch.NotFound;
        }

        var levels = new List<List<Step>> { new() { new Step(_root, -1, null) } };
        int start = 1;
        while (start < end || (start == end && end > 1))
        {
            if (levels.Count > _deepest)
            {
                return WebMatch.NotFound;
            }

            int stop = path.IndexOf('/', start, end - start);
            stop = stop < 0 ? end : stop;
            if (stop == start)
            {
                return WebMatch.NotFound;
            }

            string piece = path[start..stop];
            string plain = WebRouteSpelling.Plain(piece);
            if (WebRouteSpelling.IsPathStep(plain))
            {
                return WebMatch.NotFound;
            }

            bool isSpelledOut = plain.Length == piece.Length;
            bool isFrameworkPart = levels.Count == 1 && WebRouteSpelling.IsFrameworkWord(plain);
            List<Step> current = levels[^1];
            var next = new List<Step>();
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i].Node.Fixed.TryGetValue(plain, out WebRouteNode? fixedNode))
                {
                    if (!isSpelledOut)
                    {
                        return WebMatch.NotFound;
                    }

                    next.Add(new Step(fixedNode, i, null));
                }

                if (!isFrameworkPart && current[i].Node.Value is { } valueNode)
                {
                    next.Add(new Step(valueNode, i, piece));
                }
            }

            if (next.Count == 0)
            {
                return WebMatch.NotFound;
            }

            levels.Add(next);
            start = stop + 1;
            if (stop == end)
            {
                break;
            }
        }

        return Choose(method, levels);
    }

    private static WebMatch Choose(string method, List<List<Step>> levels)
    {
        string wanted = string.Equals(method, Head, StringComparison.Ordinal) ? Get : method;
        List<Step> last = levels[^1];
        List<int> found = FixedWordsFirst(levels, [.. Enumerable.Range(0, last.Count).Where(i => last[i].Node.Routes.Count > 0)]);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        int chosen = -1;
        foreach (int i in found)
        {
            allowed.UnionWith(last[i].Node.Routes.Keys);
            if (chosen < 0 && last[i].Node.Routes.ContainsKey(wanted))
            {
                chosen = i;
            }
        }

        if (allowed.Count == 0)
        {
            return WebMatch.NotFound;
        }

        if (allowed.Contains(Get))
        {
            allowed.Add(Head);
        }

        string[] methods = [.. MethodOrder.Where(allowed.Contains)];
        return chosen < 0
            ? new WebMatch(WebMatchOutcome.WrongMethod, null, [], methods)
            : new WebMatch(WebMatchOutcome.Found, last[chosen].Node.Routes[wanted], ValuesOf(levels, chosen), methods);
    }

    private static List<int> FixedWordsFirst(List<List<Step>> levels, List<int> candidates)
    {
        var fixedAt = candidates.ToDictionary(static i => i, i => FixedPieces(levels, i));
        for (int piece = 0; piece < levels.Count - 1 && candidates.Count > 1; piece++)
        {
            if (candidates.Any(i => fixedAt[i][piece]))
            {
                candidates.RemoveAll(i => !fixedAt[i][piece]);
            }
        }

        return candidates;
    }

    private static bool[] FixedPieces(List<List<Step>> levels, int index)
    {
        bool[] isFixed = new bool[levels.Count - 1];
        for (int level = levels.Count - 1; level > 0; level--)
        {
            Step step = levels[level][index];
            isFixed[level - 1] = step.Value is null;
            index = step.Parent;
        }

        return isFixed;
    }

    private static string[] ValuesOf(List<List<Step>> levels, int index)
    {
        var values = new List<string>();
        for (int level = levels.Count - 1; level > 0; level--)
        {
            Step step = levels[level][index];
            if (step.Value is not null)
            {
                values.Add(step.Value);
            }

            index = step.Parent;
        }

        values.Reverse();
        return [.. values];
    }

    private readonly record struct Step(WebRouteNode Node, int Parent, string? Value);
}
