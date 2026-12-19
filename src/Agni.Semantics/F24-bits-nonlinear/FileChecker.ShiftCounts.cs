using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const int LastShiftCount = 63;

    private void CheckWrittenShiftCounts() => CheckWrittenShiftCounts(_tree.Root);

    private void CheckWrittenShiftCounts(SyntaxNode node)
    {
        switch (node.Kind)
        {
            case SyntaxKind.Promise or SyntaxKind.LoopPromise or SyntaxKind.CalcStatement or SyntaxKind.TypeDeclaration or SyntaxKind.LemmaDeclaration:
            case SyntaxKind.FunctionDeclaration when new FunctionSyntax(node).IsLemma:
            case SyntaxKind.CallExpression when IsLemmaCall(node):
                return;
            case SyntaxKind.BinaryExpression when new BinarySyntax(node).Operator.Kind is TokenKind.LessLess or TokenKind.GreaterGreater:
                ReportWrittenShiftCount(new BinarySyntax(node));
                break;
            default:
                break;
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            CheckWrittenShiftCounts(child);
        }
    }

    private void ReportWrittenShiftCount(BinarySyntax shift)
    {
        if (FixedAmount(shift.Right) is not long count || count is >= 0 and <= LastShiftCount
            || !_types.TryGetValue(shift.Node, out AgniType? type) || type.Plain != AgniType.IntType)
        {
            return;
        }

        string written = Formatter.OneLine(_tree, shift.Node);
        string amount = count.ToString(CultureInfo.InvariantCulture);
        Report(
            DiagnosticCodes.ShiftCountOutOfRange,
            shift.Right.Span,
            $"'{written}' shifts by {amount} places, but an Int has only 64 bits, so a shift is by 0 to 63 places; "
            + "this one would always stop the program. Use an amount from 0 to 63.");
    }

    private long? FixedAmount(SyntaxNode amount)
    {
        SyntaxNode node = TreeReader.Unwrap(amount);
        if (_types.TryGetValue(node, out AgniType? type) && type.Plain != AgniType.IntType)
        {
            return null;
        }

        switch (node.Kind)
        {
            case SyntaxKind.LiteralExpression:
                return RuleEvaluator.WrittenValue(node) as long?;
            case SyntaxKind.UnaryExpression:
                var unary = new UnarySyntax(node);
                if (RuleEvaluator.WrittenValue(node) is long written)
                {
                    return written;
                }

                return (unary.Operator.Kind, FixedAmount(unary.Operand)) switch
                {
                    (TokenKind.Minus, long value) when value != long.MinValue => -value,
                    (TokenKind.Tilde, long value) => ~value,
                    _ => null,
                };
            case SyntaxKind.BinaryExpression:
                var binary = new BinarySyntax(node);
                return FixedAmount(binary.Left) is long left && FixedAmount(binary.Right) is long right
                    ? Combine(binary.Operator.Kind, left, right)
                    : null;
            default:
                return null;
        }
    }

    private static long? Combine(TokenKind op, long left, long right)
    {
        try
        {
            return op switch
            {
                TokenKind.Plus => checked(left + right),
                TokenKind.Minus => checked(left - right),
                TokenKind.Star => checked(left * right),
                TokenKind.Slash when right != 0 && !(left == long.MinValue && right == -1) => left / right,
                TokenKind.Percent when right != 0 => right == -1 ? 0 : left % right,
                TokenKind.Ampersand => left & right,
                TokenKind.Bar => left | right,
                TokenKind.Caret => left ^ right,
                TokenKind.LessLess when right is >= 0 and <= LastShiftCount && (left << (int)right) >> (int)right == left => left << (int)right,
                TokenKind.GreaterGreater when right is >= 0 and <= LastShiftCount => left >> (int)right,
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
