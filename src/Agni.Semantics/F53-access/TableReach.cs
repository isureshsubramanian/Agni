using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class TableReach
{
    private readonly Dictionary<SyntaxNode, CheckedFile> _bodies = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, SyntaxNode[]> _edges = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _indirect = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _escaping = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CheckedFile, SyntaxNode[]> _inFile = new(ReferenceEqualityComparer.Instance);

    internal TableReach(IReadOnlyList<CheckedFile> files)
    {
        var named = new Dictionary<string, List<SyntaxNode>>(StringComparer.Ordinal);
        foreach (CheckedFile file in files)
        {
            SyntaxNode[] bodies = [.. file.Tree.Root.DescendantNodesAndSelf().Where(static node => node.Kind is SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration or SyntaxKind.FunctionExpression)];
            _inFile[file] = bodies;
            foreach (SyntaxNode body in bodies)
            {
                _bodies[body] = file;
                if (body.Kind == SyntaxKind.FunctionExpression)
                {
                    _escaping.Add(body);
                }
                else if (body.Kind == SyntaxKind.FunctionDeclaration && TreeReader.NameToken(body) is { IsMissing: false } name)
                {
                    string text = file.Tree.TextOf(name);
                    if (!named.TryGetValue(text, out List<SyntaxNode>? list))
                    {
                        named[text] = list = [];
                    }

                    list.Add(body);
                }
            }
        }

        foreach ((SyntaxNode body, CheckedFile file) in _bodies)
        {
            _edges[body] = [.. Edges(body, file, named)];
        }
    }

    internal IReadOnlyCollection<SyntaxNode> From(SyntaxNode root)
    {
        var reached = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<SyntaxNode>();
        waiting.Push(root);
        bool everything = false;
        while (waiting.Count > 0)
        {
            SyntaxNode body = waiting.Pop();
            if (!reached.Add(body))
            {
                continue;
            }

            foreach (SyntaxNode next in _edges.GetValueOrDefault(body) ?? [])
            {
                waiting.Push(next);
            }

            if (!everything && _indirect.Contains(body))
            {
                everything = true;
                foreach (SyntaxNode next in _escaping)
                {
                    waiting.Push(next);
                }
            }
        }

        return reached;
    }

    internal SyntaxNode? BodyOf(CheckedFile file, SyntaxNode node)
    {
        SyntaxNode? best = null;
        foreach (SyntaxNode body in _inFile.GetValueOrDefault(file) ?? [])
        {
            if (body.Span.Start <= node.Span.Start && node.Span.End <= body.Span.End && (best is null || body.Span.Length < best.Span.Length))
            {
                best = body;
            }
        }

        return best;
    }

    private IEnumerable<SyntaxNode> Edges(SyntaxNode body, CheckedFile file, Dictionary<string, List<SyntaxNode>> named)
    {
        var called = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode call in body.DescendantNodesAndSelf().Skip(1).Where(static node => node.Kind == SyntaxKind.CallExpression))
        {
            called.Add(call);
            if (call.ChildNodes().FirstOrDefault() is { } callee)
            {
                called.Add(callee);
            }

            if (file.SymbolOf(call) is not (FunctionSymbol or CaseSymbol or DataTypeSymbol))
            {
                _indirect.Add(body);
            }
        }

        foreach (SyntaxNode node in body.DescendantNodesAndSelf().Skip(1))
        {
            if (node.Kind == SyntaxKind.FunctionExpression)
            {
                yield return node;
                continue;
            }

            if (file.HasType(node) && file.TypeOf(node).Kind == TypeKind.Function)
            {
                _indirect.Add(body);
            }

            if (file.SymbolOf(node) is not FunctionSymbol function)
            {
                continue;
            }

            if (function.Foreign is not null)
            {
                _indirect.Add(body);
            }

            IEnumerable<SyntaxNode> targets = Targets(function, named);
            foreach (SyntaxNode target in targets)
            {
                if (!called.Contains(node))
                {
                    _escaping.Add(target);
                }

                yield return target;
            }
        }
    }

    private IEnumerable<SyntaxNode> Targets(FunctionSymbol function, Dictionary<string, List<SyntaxNode>> named)
    {
        List<SyntaxNode> same = named.GetValueOrDefault(function.Name) ?? [];
        if (function.InterfaceOwner is not null || function.Declaration is not { Kind: SyntaxKind.FunctionDeclaration } declaration)
        {
            return same;
        }

        if (_bodies.ContainsKey(declaration))
        {
            return [declaration];
        }

        SyntaxNode[] matching = [.. same.Where(body => body.Span == declaration.Span)];
        return matching.Length > 0 ? matching : same;
    }
}
