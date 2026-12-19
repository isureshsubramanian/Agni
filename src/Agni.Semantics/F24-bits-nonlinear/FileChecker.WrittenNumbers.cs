using System.Globalization;
using System.Numerics;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string LargestInt = "9223372036854775807";

    private const string SmallestInt = "-9223372036854775808";

    private void CheckWrittenNumbers() => CheckWrittenNumbers(_tree.Root);

    private void CheckWrittenNumbers(SyntaxNode node, bool promise = false, bool rule = false)
    {
        switch (node.Kind)
        {
            case SyntaxKind.CalcStatement or SyntaxKind.LemmaDeclaration:
            case SyntaxKind.FunctionDeclaration when new FunctionSyntax(node).IsLemma:
            case SyntaxKind.CallExpression when IsLemmaCall(node):
                return;
            case SyntaxKind.Promise or SyntaxKind.LoopPromise:
                promise = true;
                break;
            case SyntaxKind.TypeDeclaration:
                promise = true;
                rule = true;
                break;
            case SyntaxKind.BinaryExpression when (!promise || rule) && new BinarySyntax(node).Operator.Kind is TokenKind.LessLess or TokenKind.GreaterGreater:
                ReportWrittenShiftCount(new BinarySyntax(node));
                break;
            case SyntaxKind.BinaryExpression when new BinarySyntax(node).Operator.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent:
                ReportWrittenArithmetic(new BinarySyntax(node));
                break;
            case SyntaxKind.UnaryExpression when new UnarySyntax(node).Operator.Kind == TokenKind.Minus:
                ReportWrittenNegation(new UnarySyntax(node));
                break;
            default:
                break;
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            CheckWrittenNumbers(child, promise, rule);
        }
    }

    private void ReportWrittenArithmetic(BinarySyntax binary)
    {
        if (!IsIntNode(binary.Node))
        {
            return;
        }

        TokenKind op = binary.Operator.Kind;
        string written = Formatter.OneLine(_tree, binary.Node);
        if (IsWrittenZeroDivision(binary))
        {
            SyntaxNode divisor = TreeReader.Unwrap(binary.Right);
            string by = RuleEvaluator.WrittenValue(divisor) is long
                ? "divides by zero"
                : $"divides by '{Formatter.OneLine(_tree, divisor)}', which works out to 0";
            Report(
                DiagnosticCodes.WrittenDivisionByZero,
                binary.Node.Span,
                $"'{written}' {by}, so this line would always stop the program. Divide by a number other than 0.");
            return;
        }

        if (WrittenNumber(binary.Left) is not long left || WrittenNumber(binary.Right) is not long right)
        {
            return;
        }

        if (Combine(op, left, right) is not null)
        {
            return;
        }

        BigInteger exact = op switch
        {
            TokenKind.Plus => (BigInteger)left + right,
            TokenKind.Minus => (BigInteger)left - right,
            TokenKind.Star => (BigInteger)left * right,
            _ => (BigInteger)left / right,
        };
        ReportWrittenOverflow(binary.Node, written, exact);
    }

    private void ReportWrittenNegation(UnarySyntax unary)
    {
        if (!IsIntNode(unary.Node) || RuleEvaluator.WrittenValue(unary.Node) is long || WrittenNumber(unary.Operand) is not long.MinValue)
        {
            return;
        }

        ReportWrittenOverflow(unary.Node, Formatter.OneLine(_tree, unary.Node), -(BigInteger)long.MinValue);
    }

    private void ReportWrittenOverflow(SyntaxNode node, string written, BigInteger exact)
    {
        string value = exact.ToString(CultureInfo.InvariantCulture);
        string side = exact.Sign > 0 ? "above the largest Int, " + LargestInt : "below the smallest Int, " + SmallestInt;
        Report(
            DiagnosticCodes.WrittenNumbersOverflow,
            node.Span,
            $"'{written}' works out to {value}, which is {side}, so this line would always stop the program. "
            + "Change the numbers so the answer fits in an Int.");
    }

    private bool IsWrittenZeroDivision(BinarySyntax binary) =>
        binary.Operator.Kind is TokenKind.Slash or TokenKind.Percent && WrittenNumber(binary.Right) is 0;

    private bool HasWrittenNumberStop(SyntaxNode node) => node.DescendantNodesAndSelf().Any(IsWrittenNumberStop);

    private bool IsWrittenNumberStop(SyntaxNode node)
    {
        node = TreeReader.Unwrap(node);
        if (!IsIntNode(node))
        {
            return false;
        }

        if (node.Kind == SyntaxKind.UnaryExpression && new UnarySyntax(node) is var unary)
        {
            return unary.Operator.Kind == TokenKind.Minus && RuleEvaluator.WrittenValue(node) is not long && WrittenNumber(unary.Operand) is long.MinValue;
        }

        if (node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node) is { Operator.Kind: TokenKind.LessLess or TokenKind.GreaterGreater } shift)
        {
            return WrittenNumber(shift.Right) is long count && count is < 0 or > LastShiftCount;
        }

        if (node.Kind != SyntaxKind.BinaryExpression || new BinarySyntax(node) is not { Operator.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent } binary)
        {
            return false;
        }

        return IsWrittenZeroDivision(binary)
            || (WrittenNumber(binary.Left) is long left && WrittenNumber(binary.Right) is long right && Combine(binary.Operator.Kind, left, right) is null);
    }

    private bool IsIntNode(SyntaxNode node) =>
        _types.TryGetValue(node, out AgniType? type) && type.Plain == AgniType.IntType;

    private long? WrittenNumber(SyntaxNode expression)
    {
        SyntaxNode node = TreeReader.Unwrap(expression);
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

                return (unary.Operator.Kind, WrittenNumber(unary.Operand)) switch
                {
                    (TokenKind.Minus, long value) when value != long.MinValue => -value,
                    (TokenKind.Tilde, long value) => ~value,
                    _ => null,
                };
            case SyntaxKind.BinaryExpression:
                var binary = new BinarySyntax(node);
                return WrittenNumber(binary.Left) is long left && WrittenNumber(binary.Right) is long right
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
                TokenKind.LessLess when right is >= 0 and <= LastShiftCount => left << (int)right,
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
