using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckNothingInstantiations()
    {
        foreach ((SyntaxNode site, IReadOnlyList<AgniType> arguments) in _typeArguments)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!arguments.Contains(AgniType.Nothing) || _symbols.GetValueOrDefault(site) is not FunctionSymbol function)
            {
                continue;
            }

            if (NothingValueSite(function, arguments, []) is { } needed)
            {
                TextSpan span = site.Kind == SyntaxKind.CallExpression ? new CallSyntax(site).Callee.Span : site.Span;
                ReportNothingInstantiation(span, function, needed);
            }
        }
    }

    private SourceLocation? NothingValueSite(FunctionSymbol function, IReadOnlyList<AgniType> arguments, HashSet<(FunctionSymbol, string)> visited)
    {
        if (function.Declaration is not { Kind: SyntaxKind.FunctionDeclaration } declaration)
        {
            return null;
        }

        AgniType[] nothing = [.. function.TypeParameters.Where((_, i) => arguments[i] == AgniType.Nothing)];
        string mask = string.Join(",", nothing.Select(static parameter => parameter.Name));
        if (!visited.Add((function, mask)))
        {
            return null;
        }

        AgniType Replace(AgniType type) => GenericData.Replace(type, t => nothing.Contains(t) ? AgniType.Nothing : t);
        CheckedFile? imported = _fileScope.Modules?.FileOf(function);
        SourceFile source = imported?.Tree.File ?? _file;
        SourceLocation At(SyntaxNode node) => new(source, node.Span);
        AgniType? TypeOf(SyntaxNode node) => imported?.TypeOf(node) ?? _types.GetValueOrDefault(node);
        Symbol? SymbolOf(SyntaxNode node) => imported?.SymbolOf(node) ?? _symbols.GetValueOrDefault(node);

        if (function.Parameters.Any(p => Replace(p.Type) is { Kind: TypeKind.Nothing or TypeKind.Error }))
        {
            return At(declaration.ChildNode(SyntaxKind.ParameterList) ?? declaration);
        }

        if (Replace(function.ReturnType).IsError && !function.ReturnType.IsError)
        {
            return At(declaration.ChildNode(SyntaxKind.ReturnType) ?? declaration);
        }

        foreach (SyntaxNode node in declaration.DescendantNodesAndSelf())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            AgniType? type = TypeOf(node);
            if (type is not null && !type.IsError && Replace(type).IsError)
            {
                return At(node);
            }

            if (node.Kind == SyntaxKind.NameExpression && type is { Kind: TypeKind.TypeParameter }
                && Replace(type) == AgniType.Nothing && SymbolOf(node) is LocalSymbol)
            {
                return At(node);
            }

            IEnumerable<SyntaxNode> children = node.Kind == SyntaxKind.CallExpression
                ? node.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes()
                    .Where(static n => n.Kind == SyntaxKind.Argument)
                    .Select(TreeReader.FirstExpression).OfType<SyntaxNode>() ?? []
                : node.ChildNodes();
            foreach (SyntaxNode child in children)
            {
                if (SyntaxFacts.IsExpression(child.Kind) && TypeOf(child) is { Kind: TypeKind.TypeParameter } childType
                    && Replace(childType) == AgniType.Nothing && NeedsValue(node, child, SymbolOf(node)))
                {
                    return At(child);
                }
            }

            if (node.Kind == SyntaxKind.NameExpression && node.FirstToken.Kind == TokenKind.ResultKeyword
                && Replace(function.ReturnType) == AgniType.Nothing)
            {
                return At(node);
            }

            IReadOnlyList<AgniType>? callArguments = imported?.TypeArgumentsOf(node) ?? _typeArguments.GetValueOrDefault(node);
            if (SymbolOf(node) is FunctionSymbol called && callArguments is { Count: > 0 })
            {
                AgniType[] applied = [.. callArguments.Select(Replace)];
                if (applied.Any(static t => t.IsError))
                {
                    return At(node);
                }

                if (applied.Contains(AgniType.Nothing) && NothingValueSite(called, applied, visited) is { } nested)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static bool NeedsValue(SyntaxNode parent, SyntaxNode expression, Symbol? symbol) => parent.Kind switch
    {
        SyntaxKind.ExpressionStatement or SyntaxKind.ReturnStatement or SyntaxKind.ParenthesizedExpression
            or SyntaxKind.ParallelExpression => false,
        SyntaxKind.MatchArm => ArmBody(parent) != expression,
        SyntaxKind.LetStatement => TreeReader.FirstTokenOf(parent, TokenKind.Underscore) is null,
        SyntaxKind.UnaryExpression => parent.FirstToken.Kind != TokenKind.AwaitKeyword,
        SyntaxKind.Argument => false,
        SyntaxKind.CallExpression => symbol is not CaseSymbol { Name: BuiltInTypes.Ok, Owner.Type.Kind: TypeKind.Result },
        _ => true,
    };

    private void ReportNothingInstantiation(TextSpan span, FunctionSymbol function, SourceLocation needed)
    {
        int line = needed.File.GetPosition(needed.Span.Start).Line;
        string place = ReferenceEquals(_file, needed.File)
            ? $"line {line}"
            : $"{System.IO.Path.GetFileName(needed.File.Path)}, line {line}";
        Report(DiagnosticCodes.NothingIsNotAValueType, span,
            $"This use of '{function.Name}' makes a type parameter Nothing, but a value is needed at {place}. Supply a value-producing argument, or change the code that needs the value.",
            [new RelatedLocation(needed, "a value is needed here")]);
    }
}
