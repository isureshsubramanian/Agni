using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record CallerImpact(string[] Direct, string[] Indirect, string? Incomplete)
{
    public bool Complete => Incomplete is null;
}

internal sealed class CallerIndex
{
    private const int MaxFunctions = 4096;
    private const int MaxElements = 131072;
    private const int MaxCallers = 64;
    private const string TooLarge = "The caller index reached its size limit.";
    private const string Dynamic = "Calls through function values or interfaces may have additional targets.";
    private readonly Dictionary<string, SyntaxNode> declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, HashSet<string>> incoming = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, CallerImpact> results = new(StringComparer.Ordinal);
    private int remainingVisits = 65536;
    private int remainingCharacters = 65536;
    private string? incomplete;

    internal static CallerIndex Build(CheckedFile file, ContractSheet sheet, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var index = new CallerIndex();
        if (sheet.Interfaces.Count > MaxFunctions)
        {
            index.incomplete = TooLarge;
            return index;
        }

        var names = new Dictionary<TextSpan, string>();
        foreach (SheetFunction function in sheet.Functions.Concat(sheet.Interfaces.SelectMany(item => item.Members)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (names.Count == MaxFunctions || function.Name.Length > 256 || !names.TryAdd(function.NameSpan, function.Name))
            {
                index.incomplete = TooLarge;
                return index;
            }
        }

        int remaining = MaxElements;
        var work = new Stack<(SyntaxNode Node, string? Caller, bool Callee)>();
        work.Push((file.Tree.Root, null, false));
        while (work.TryPop(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, caller, callee) = item;
            remaining -= node.Children.Count;
            if (remaining < 0)
            {
                index.incomplete = TooLarge;
                break;
            }

            if (node.Kind is SyntaxKind.FunctionDeclaration or SyntaxKind.InterfaceMember)
            {
                SyntaxToken token = node.Kind == SyntaxKind.FunctionDeclaration
                    ? new FunctionSyntax(node).Name : new InterfaceMemberSyntax(node).Name;
                caller = names.GetValueOrDefault(token.Span);
                if (caller is not null)
                {
                    index.declarations.Add(caller, node);
                }
            }

            bool call = node.Kind == SyntaxKind.CallExpression;
            if (caller is not null && file.SymbolOf(node) is FunctionSymbol target)
            {
                if (call)
                {
                    index.AddCall(target, caller);
                }
                else if (!callee && node.Kind is SyntaxKind.NameExpression or SyntaxKind.FieldAccessExpression
                    && target.Declaration is not null && target.Foreign is null)
                {
                    index.incomplete = Dynamic;
                }
            }

            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                if (node.Children[i] is SyntaxNode child)
                {
                    work.Push((child, caller, call && i == 0));
                }
            }
        }

        return index;
    }

    private void AddCall(FunctionSymbol target, string caller)
    {
        if (target.InterfaceOwner is not null || target.ValueOf is not null)
        {
            incomplete = Dynamic;
        }

        if (target.ValueOf is not null || target.Declaration is not { } declaration || target.Foreign is not null)
        {
            return;
        }

        if (!incoming.TryGetValue(declaration, out var callers))
        {
            callers = new HashSet<string>(StringComparer.Ordinal);
            incoming.Add(declaration, callers);
        }

        callers.Add(caller);
    }

    internal CallerImpact Of(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (results.TryGetValue(name, out var existing))
        {
            return existing;
        }

        if (!declarations.TryGetValue(name, out var root))
        {
            return new([], [], incomplete ?? "The declaration is absent from the current contract.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { name };
        var queue = new Queue<SyntaxNode>();
        queue.Enqueue(root);
        var direct = new List<string>();
        var indirect = new List<string>();
        while (queue.TryDequeue(out var current))
        {
            if (!incoming.TryGetValue(current, out var callers))
            {
                continue;
            }

            foreach (string caller in callers.Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (remainingVisits == 0)
                {
                    return Finish("The caller traversal reached its work limit.");
                }

                remainingVisits--;
                if (!visited.Add(caller))
                {
                    continue;
                }

                if (direct.Count + indirect.Count == MaxCallers)
                {
                    return Finish("Only the first 64 callers are shown.");
                }

                if (caller.Length > remainingCharacters)
                {
                    return Finish("The caller output reached its size limit.");
                }

                remainingCharacters -= caller.Length;
                (ReferenceEquals(current, root) ? direct : indirect).Add(caller);
                queue.Enqueue(declarations[caller]);
            }
        }

        return Finish(incomplete);

        CallerImpact Finish(string? reason)
        {
            var impact = new CallerImpact([.. direct], [.. indirect.Order(StringComparer.Ordinal)], reason);
            results.Add(name, impact);
            return impact;
        }
    }
}
