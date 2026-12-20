using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private bool _proofOnly;

    private bool LowerProof(SyntaxNode statement, List<CoreStatement> into)
    {
        switch (statement.Kind)
        {
            case SyntaxKind.CalcStatement:
                into.Add(LowerCalc(statement));
                return true;
            case SyntaxKind.HoleStatement:
                into.Add(new CoreProof(CoreProofKind.Hole, [], [], null, "??", statement.Span));
                return true;
            case SyntaxKind.AssertStatement when _proofOnly:
            {
                SyntaxNode condition = Expression(statement);
                var steps = new List<CoreStatement>();
                CoreExpression value = LowerValue(condition, steps);
                string text = Formatter.OneLine(_file.Tree, condition);
                into.Add(new CoreProof(CoreProofKind.Assert, steps, [new CoreProofGoal(value, text, condition.Span)], value, "assert " + text, statement.Span));
                return true;
            }

            case SyntaxKind.ExpressionStatement when LemmaCalled(statement) is { } lemma:
            {
                var steps = new List<CoreStatement>();
                LowerEffect(Expression(statement), statement.Span, steps);
                into.Add(new CoreProof(CoreProofKind.LemmaCall, steps, [], null, Formatter.OneLine(_file.Tree, Expression(statement)), statement.Span)
                {
                    Lemma = Names.Function(lemma),
                });
                return true;
            }

            default:
                return false;
        }
    }

    private FunctionSymbol? LemmaCalled(SyntaxNode statement) =>
        statement.ChildNodes().FirstOrDefault(static n => SyntaxFacts.IsExpression(n.Kind)) is { } expression
        && Unwrap(expression) is { Kind: SyntaxKind.CallExpression } call
        && _file.SymbolOf(call) is FunctionSymbol function
        && ProofCode.IsLemma(function)
            ? function
            : null;

    private CoreProof LowerCalc(SyntaxNode calc)
    {
        SyntaxNode[] terms = [.. calc.ChildNodes().Where(static n => SyntaxFacts.IsExpression(n.Kind))];
        SyntaxToken[] operators = [.. calc.ChildTokens().Where(static t => t.Kind is TokenKind.EqualEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)];
        var steps = new List<CoreStatement>();
        var values = new List<CoreExpression>();
        foreach (SyntaxNode term in terms)
        {
            values.Add(LowerValue(term, steps));
        }

        var goals = new List<CoreProofGoal>();
        for (int i = 0; i + 1 < values.Count && i < operators.Length; i++)
        {
            goals.Add(new CoreProofGoal(
                new CorePrimitive(Comparison(operators[i].Kind), [values[i], values[i + 1]], CoreType.Bool, operators[i].Span),
                Formatter.OneLine(_file.Tree, terms[i]) + " " + _file.Tree.TextOf(operators[i]) + " " + Formatter.OneLine(_file.Tree, terms[i + 1]),
                TextSpanOf(terms[i], terms[i + 1])));
        }

        CoreExpression? conclusion = null;
        string text = "calc";
        if (values.Count >= 2 && operators.Length > 0)
        {
            TokenKind strongest = ProofCode.Strongest(operators.Select(static o => o.Kind));
            conclusion = new CorePrimitive(Comparison(strongest), [values[0], values[^1]], CoreType.Bool, calc.Span);
            text = "calc " + Formatter.OneLine(_file.Tree, terms[0]) + " " + TokenFacts.FixedText(strongest) + " " + Formatter.OneLine(_file.Tree, terms[^1]);
        }

        return new CoreProof(CoreProofKind.Calc, steps, goals, conclusion, text, calc.Span);
    }

    private static Agni.Diagnostics.TextSpan TextSpanOf(SyntaxNode first, SyntaxNode last) =>
        Agni.Diagnostics.TextSpan.FromBounds(first.Span.Start, last.Span.End);

    private static CoreOperation Comparison(TokenKind kind) => kind switch
    {
        TokenKind.Less => CoreOperation.Less,
        TokenKind.LessEqual => CoreOperation.LessEqual,
        TokenKind.Greater => CoreOperation.Greater,
        TokenKind.GreaterEqual => CoreOperation.GreaterEqual,
        _ => CoreOperation.Equal,
    };
}
