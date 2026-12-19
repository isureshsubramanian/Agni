using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static bool RangeFits(AgniType wanted, AgniType given) =>
        given == wanted
        || (given.Kind == TypeKind.Range
            && (wanted.Kind == TypeKind.Range ? given.Range!.Descends(wanted.Range!) : given.Plain == wanted));

    private static AgniType? ExpectedCoversAll(AgniType? expected, IEnumerable<AgniType> types) =>
        expected is { IsError: false } wanted && types.Where(t => !t.IsError).All(t => RangeFits(wanted, t)) ? wanted : null;

    private static AgniType? PlainJoin(IEnumerable<AgniType> types)
    {
        AgniType[] seen = [.. types.Where(t => !t.IsError).Distinct()];
        if (seen.Length < 2)
        {
            return null;
        }

        AgniType plain = seen[0].Plain;
        return seen.Contains(plain) && seen.All(t => t.Plain == plain) ? plain : null;
    }

    private AgniType VarTypeFromRange(SyntaxNode statement, string name, AgniType valueType)
    {
        if (valueType.Kind != TypeKind.Range || _currentBlock is not { } block)
        {
            return valueType;
        }

        foreach (SyntaxNode assignment in block.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.AssignmentStatement && n.Span.Start >= statement.Span.End))
        {
            if (assignment.ChildNodes().FirstOrDefault() is not { } target
                || TreeReader.Unwrap(target) is not { Kind: SyntaxKind.NameExpression } place
                || !string.Equals(TextOf(place), name, StringComparison.Ordinal))
            {
                continue;
            }

            bool compound = !assignment.ChildTokens().Any(t => t.Kind == TokenKind.Equal);
            SyntaxNode? value = assignment.ChildNodes().Skip(1).FirstOrDefault(n => TreeReader.IsExpression(n.Kind));
            if (compound || value is null || KnownValueType(value) is not { } known || !RangeFits(valueType, known))
            {
                return valueType.Plain;
            }
        }

        return valueType;
    }

    private AgniType? KnownValueType(SyntaxNode value)
    {
        value = TreeReader.Unwrap(value);
        if (value.Kind == SyntaxKind.NameExpression)
        {
            return _scope.Lookup(TextOf(value)) is { } symbol and not FunctionSymbol ? symbol.Type : null;
        }

        if (value.Kind == SyntaxKind.CallExpression && TreeReader.Unwrap(new CallSyntax(value).Callee) is { Kind: SyntaxKind.NameExpression } callee
            && _scope.Lookup(TextOf(callee)) is FunctionSymbol { IsGeneric: false } function)
        {
            return function.ReturnType;
        }

        return null;
    }
}
