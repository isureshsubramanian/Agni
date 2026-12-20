using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<Symbol, SyntaxNode> _rangeVars = new(ReferenceEqualityComparer.Instance);

    internal IReadOnlySet<SyntaxNode> PlainVars { get; init; } = new HashSet<SyntaxNode>();

    internal HashSet<SyntaxNode> RangeVarsNotKept { get; } = new(ReferenceEqualityComparer.Instance);

    private static bool RangeFits(AgniType wanted, AgniType given) =>
        given == wanted
        || (given.Kind == TypeKind.Range
            && (wanted.Kind == TypeKind.Range ? given.Range!.Descends(wanted.Range!) : given.Plain == wanted));

    private readonly Dictionary<SyntaxNode, SyntaxNode> _writtenKeeps = new(ReferenceEqualityComparer.Instance);

    private static bool WrittenValueFor(AgniType wanted, AgniType given, SyntaxNode value) =>
        wanted.Kind == TypeKind.Range && given.Kind != TypeKind.Range && given == wanted.Plain
        && RuleEvaluator.WrittenValue(value) is long or double or string;

    private void KeepWrittenValue(SyntaxNode value, bool decided)
    {
        if (!decided && _writtenKeeps.TryGetValue(value, out SyntaxNode? rangeVar))
        {
            RangeVarsNotKept.Add(rangeVar);
        }
    }

    private AgniType? ExpectedCoversAll(AgniType? expected, IEnumerable<AgniType> types) =>
        expected is { IsError: false } wanted && types.Where(t => !t.IsError).All(t => RangeFits(wanted, t) || InterfaceWidens(wanted, t)) ? wanted : null;

    private readonly HashSet<SyntaxNode> _softLiterals = new(ReferenceEqualityComparer.Instance);

    private static AgniType? PlainJoin(IEnumerable<AgniType> types)
    {
        AgniType[] seen = [.. types.Where(t => !t.IsError).Distinct()];
        if (seen.Length < 2)
        {
            return null;
        }

        AgniType plain = DeepPlain(seen[0]);
        return seen.All(t => DeepPlain(t) == plain) ? plain : null;
    }

    private static AgniType DeepPlain(AgniType type) => type.Kind switch
    {
        TypeKind.Range => type.Plain,
        TypeKind.List when type.Element is { } item => CollectionTypes.ListOf(DeepPlain(item)),
        TypeKind.Set when type.Element is { } item => CollectionTypes.SetOf(DeepPlain(item)),
        TypeKind.Map when type.Key is { } key && type.Element is { } item => CollectionTypes.MapOf(DeepPlain(key), DeepPlain(item)),
        TypeKind.Option when type.Element is { } item => BuiltInTypes.OptionOf(DeepPlain(item)),
        TypeKind.Result when type.Element is { } item && type.Failure is { } failure => BuiltInTypes.ResultOf(DeepPlain(item), DeepPlain(failure)),
        _ => type,
    };

    private static bool HoldsRange(AgniType type) => type.Kind != TypeKind.Range && DeepPlain(type) != type;

    private static bool WidensTo(AgniType joined, AgniType type) =>
        type != joined && type.Kind != TypeKind.Range && !type.IsError && DeepPlain(type) == joined;

    private static AgniType? JoinHint(AgniType? type) => type is { Kind: TypeKind.Range } ? type.Plain : type;

    private void MarkSoftLiteral(SyntaxNode? value, AgniType? hint)
    {
        if (value is not null && hint is not null && HoldsRange(hint)
            && TreeReader.Unwrap(value) is { Kind: SyntaxKind.ListExpression or SyntaxKind.MapExpression } literal)
        {
            _softLiterals.Add(literal);
        }
    }

    private void MarkSoftTail(SyntaxNode body, AgniType? hint)
    {
        SyntaxNode? last = body.Kind == SyntaxKind.Block ? TreeReader.Statements(body).LastOrDefault() : body;
        if (last is { Kind: SyntaxKind.ExpressionStatement })
        {
            MarkSoftLiteral(TreeReader.FirstExpression(last), hint);
        }
    }
}
