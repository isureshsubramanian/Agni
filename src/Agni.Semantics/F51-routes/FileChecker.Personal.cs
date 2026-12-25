using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<Symbol, FieldSymbol> _personalValues = new(ReferenceEqualityComparer.Instance);

    private FieldSymbol? PersonalOf(SyntaxNode node) => _symbols.GetValueOrDefault(node) switch
    {
        FieldSymbol field when WebLogNames.IsPersonal(field) => field,
        LocalSymbol local => _personalValues.GetValueOrDefault(local),
        _ => null,
    };

    private FieldSymbol? PersonalIn(SyntaxNode value) =>
        value.DescendantNodesAndSelf().Select(PersonalOf).FirstOrDefault(static field => field is not null);

    private FieldSymbol? PersonalPath(SyntaxNode? value)
    {
        while (value is not null)
        {
            SyntaxNode written = TreeReader.Unwrap(value);
            if (PersonalOf(written) is { } field)
            {
                return field;
            }

            value = written.Kind is SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.CallExpression or SyntaxKind.TryExpression
                ? TreeReader.FirstExpression(written)
                : null;
        }

        return null;
    }

    private void MarkPersonal(Symbol? bound, FieldSymbol? field)
    {
        if (bound is LocalSymbol && field is not null)
        {
            _personalValues[bound] = field;
        }
    }

    private void MarkPersonalPattern(SyntaxNode pattern, FieldSymbol? field)
    {
        if (field is null)
        {
            return;
        }

        foreach (SyntaxNode part in pattern.DescendantNodesAndSelf())
        {
            MarkPersonal(_symbols.GetValueOrDefault(part), field);
        }
    }
}
