using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private HashSet<Symbol>? _ruleValues;

    private void CheckRulesThatNeverHold(HashSet<RangeTypeSymbol> usable)
    {
        foreach (RangeTypeSymbol range in _rangeTypes.Values.OrderBy(r => r.Declaration!.Span.Start))
        {
            IReadOnlyList<RangeTypeSymbol> chain = range.Chain;
            if (!chain.All(usable.Contains))
            {
                continue;
            }

            _ruleValues = new HashSet<Symbol>(chain.Select(r => r.Value), ReferenceEqualityComparer.Instance);
            try
            {
                if (chain.Count > 1 && RulesNeverHold(chain.Take(chain.Count - 1)))
                {
                    continue;
                }

                if (!RulesNeverHold(chain))
                {
                    continue;
                }
            }
            finally
            {
                _ruleValues = null;
            }

            string parents = chain.Count == 1
                ? string.Empty
                : " together with the rule" + (chain.Count == 2 ? " of " : "s of ")
                    + string.Join(" and ", chain.Take(chain.Count - 1).Select(r => $"{r.Name} ('{r.RuleText}')"));
            Report(
                DiagnosticCodes.RangeRuleNeverHolds,
                range.Rule.Span,
                $"No value meets the rule of {range.Name}, '{range.RuleText}'{parents}, so {range.Name} could never hold a value "
                + $"and every promise about one would count as proved while saying nothing. Correct the rule so that the values meant really meet it.");
        }
    }

    private bool RulesNeverHold(IEnumerable<RangeTypeSymbol> chain)
    {
        var guards = new List<SyntaxNode>();
        foreach (RangeTypeSymbol range in chain)
        {
            AddRuleGuards(range.Rule, guards);
        }

        return guards.Any(g => PartNeverHolds(g, guards, 0));
    }

    private bool NeverHolds(SyntaxNode node, List<SyntaxNode> outer, int depth)
    {
        List<SyntaxNode> guards = [.. outer];
        int start = guards.Count;
        AddRuleGuards(node, guards);
        for (int i = start; i < guards.Count; i++)
        {
            if (PartNeverHolds(guards[i], guards, depth))
            {
                return true;
            }
        }

        return false;
    }

    private bool PartNeverHolds(SyntaxNode part, List<SyntaxNode> guards, int depth)
    {
        part = TreeReader.Unwrap(part);
        if (depth > 32)
        {
            return false;
        }

        if (part.Kind == SyntaxKind.LiteralExpression && part.ChildTokens().FirstOrDefault() is { Kind: TokenKind.FalseKeyword })
        {
            return true;
        }

        if (part.Kind != SyntaxKind.BinaryExpression)
        {
            return false;
        }

        var binary = new BinarySyntax(part);
        if (binary.Operator.Kind == TokenKind.OrKeyword)
        {
            return NeverHolds(binary.Left, guards, depth + 1) && NeverHolds(binary.Right, guards, depth + 1);
        }

        if (binary.Operator.Kind is not (TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual
            or TokenKind.EqualEqual or TokenKind.BangEqual)
            || !IsWholeNumber(binary.Left) || !IsWholeNumber(binary.Right))
        {
            return false;
        }

        if (binary.Operator.Kind is TokenKind.Less or TokenKind.Greater or TokenKind.BangEqual && SameRuleValue(binary.Left, binary.Right))
        {
            return true;
        }

        var a = RuleBounds(binary.Left, guards);
        var b = RuleBounds(binary.Right, guards);
        if (a.Low > a.High || b.Low > b.High)
        {
            return true;
        }

        return binary.Operator.Kind switch
        {
            TokenKind.Less => a.Low >= b.High,
            TokenKind.LessEqual => a.Low > b.High,
            TokenKind.Greater => a.High <= b.Low,
            TokenKind.GreaterEqual => a.High < b.Low,
            TokenKind.EqualEqual => a.High < b.Low || b.High < a.Low,
            _ => a.Low == a.High && b.Low == b.High && a.Low == b.Low,
        };
    }

    private bool IsWholeNumber(SyntaxNode node) =>
        _types.TryGetValue(TreeReader.Unwrap(node), out AgniType? type) && (type == AgniType.IntType || type == AgniType.Byte);
}
