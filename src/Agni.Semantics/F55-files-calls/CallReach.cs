using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class CallReach
{
    private readonly Dictionary<FunctionSymbol, string> _changing = new(ReferenceEqualityComparer.Instance);

    public CallReach(IReadOnlyList<CheckedFile> files)
    {
        var calls = new Dictionary<FunctionSymbol, List<FunctionSymbol>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in files)
        {
            foreach (FunctionSymbol function in file.Functions.Concat(file.DataTypes.SelectMany(static d => d.Members).Select(static m => m.Function)))
            {
                if (function.Declaration is not { } declaration || calls.ContainsKey(function))
                {
                    continue;
                }

                var called = new List<FunctionSymbol>();
                foreach (SyntaxNode call in declaration.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
                {
                    if (file.WebCalls.Calls.TryGetValue(call, out WebCallUse? use))
                    {
                        string name = "web_" + use.Method;
                        if (!string.Equals(use.Method, "get", StringComparison.Ordinal))
                        {
                            _changing.TryAdd(function, $"calls another site with '{name}', which may change something there");
                        }
                    }
                    else if (file.SymbolOf(call) is FunctionSymbol callee)
                    {
                        called.Add(callee);
                    }
                }

                calls[function] = called;
            }
        }

        Spread(calls, _changing);
    }

    public string? Changing(FunctionSymbol function) => _changing.GetValueOrDefault(function);

    private static void Spread(Dictionary<FunctionSymbol, List<FunctionSymbol>> calls, Dictionary<FunctionSymbol, string> reached)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((FunctionSymbol function, List<FunctionSymbol> called) in calls)
            {
                if (reached.ContainsKey(function))
                {
                    continue;
                }

                if (called.FirstOrDefault(reached.ContainsKey) is { } callee)
                {
                    reached[function] = $"calls '{callee.Name}', which {reached[callee]}";
                    changed = true;
                }
            }
        }
    }
}
