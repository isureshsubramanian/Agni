using System.Globalization;
using System.Numerics;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string LargestInt = "9223372036854775807";

    private const string SmallestInt = "-9223372036854775808";

    private Dictionary<SyntaxNode, long?>? _writtenPlain;

    private Dictionary<SyntaxNode, long?>? _writtenMaths;

    private void CheckWrittenNumbers()
    {
        _writtenPlain = new Dictionary<SyntaxNode, long?>(ReferenceEqualityComparer.Instance);
        _writtenMaths = new Dictionary<SyntaxNode, long?>(ReferenceEqualityComparer.Instance);
        try
        {
            CheckWrittenNumbers(_tree.Root, false);
        }
        finally
        {
            _writtenPlain = null;
            _writtenMaths = null;
        }
    }

    private void CheckWrittenNumbers(SyntaxNode node, bool maths)
    {
        switch (node.Kind)
        {
            case SyntaxKind.CalcStatement or SyntaxKind.LemmaDeclaration:
            case SyntaxKind.FunctionDeclaration when new FunctionSyntax(node).IsLemma:
            case SyntaxKind.CallExpression when IsLemmaCall(node):
                return;
            case SyntaxKind.Promise when TreeReader.Has(node, TokenKind.RequiresKeyword) || TreeReader.Has(node, TokenKind.EnsuresKeyword):
            case SyntaxKind.LoopPromise when TreeReader.Has(node, TokenKind.InvariantKeyword):
            case SyntaxKind.TypeDeclaration:
                maths = true;
                break;
            case SyntaxKind.BinaryExpression when new BinarySyntax(node).Operator.Kind is TokenKind.LessLess or TokenKind.GreaterGreater:
                ReportWrittenShiftCount(new BinarySyntax(node), maths);
                if (maths)
                {
                    ReportWrittenMathsShift(new BinarySyntax(node));
                }

                break;
            case SyntaxKind.BinaryExpression when new BinarySyntax(node).Operator.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent:
                ReportWrittenArithmetic(new BinarySyntax(node), maths);
                break;
            case SyntaxKind.UnaryExpression when new UnarySyntax(node).Operator.Kind == TokenKind.Minus:
                ReportWrittenNegation(new UnarySyntax(node), maths);
                break;
            default:
                break;
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            CheckWrittenNumbers(child, maths);
        }
    }

    private void ReportWrittenMathsShift(BinarySyntax shift)
    {
        if (!IsIntNode(shift.Node) || WrittenNumber(shift.Left, true) is not long left || WrittenNumber(shift.Right, true) is not long count
            || count is < 0 or > LastShiftCount || Combine(TokenKind.LessLess, left, count, true) is not null)
        {
            return;
        }

        ReportWrittenOverflow(shift.Node, Formatter.OneLine(_tree, shift.Node), (BigInteger)left << (int)count, mathsShift: true);
    }

    private void ReportWrittenArithmetic(BinarySyntax binary, bool maths)
    {
        if (!IsIntNode(binary.Node))
        {
            return;
        }

        TokenKind op = binary.Operator.Kind;
        if (IsWrittenZeroDivision(binary))
        {
            SyntaxNode divisor = TreeReader.Unwrap(binary.Right);
            string by = RuleEvaluator.WrittenValue(divisor) is long
                ? "divides by zero"
                : $"divides by '{Formatter.OneLine(_tree, divisor)}', which works out to 0";
            Report(
                DiagnosticCodes.WrittenDivisionByZero,
                binary.Node.Span,
                $"'{Formatter.OneLine(_tree, binary.Node)}' {by}, so this line would always stop the program. Divide by a number other than 0.");
            return;
        }

        if (WrittenNumber(binary.Left, maths) is not long left || WrittenNumber(binary.Right, maths) is not long right)
        {
            return;
        }

        if (Combine(op, left, right, maths) is not null)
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
        ReportWrittenOverflow(binary.Node, Formatter.OneLine(_tree, binary.Node), exact);
    }

    private void ReportWrittenNegation(UnarySyntax unary, bool maths)
    {
        if (!IsIntNode(unary.Node) || RuleEvaluator.WrittenValue(unary.Node) is long || WrittenNumber(unary.Operand, maths) is not long.MinValue)
        {
            return;
        }

        ReportWrittenOverflow(unary.Node, Formatter.OneLine(_tree, unary.Node), -(BigInteger)long.MinValue);
    }

    private void ReportWrittenOverflow(SyntaxNode node, string written, BigInteger exact, bool mathsShift = false)
    {
        string value = exact.ToString(CultureInfo.InvariantCulture);
        string side = exact.Sign > 0 ? "above the largest Int, " + LargestInt : "below the smallest Int, " + SmallestInt;
        string meaning = mathsShift ? " (in a promise, a loop invariant or a type rule, '<<' multiplies by a power of two and must not lose bits)" : "";
        Report(
            DiagnosticCodes.WrittenNumbersOverflow,
            node.Span,
            $"'{written}' works out to {value}{meaning}, which is {side}, so this line would always stop the program. "
            + "Change the numbers so the answer fits in an Int.");
    }

    private bool IsWrittenZeroDivision(BinarySyntax binary, bool maths = false) =>
        binary.Operator.Kind is TokenKind.Slash or TokenKind.Percent && WrittenNumber(binary.Right, maths) is 0;

    private bool HasWrittenNumberStop(SyntaxNode node, bool maths = false) => node.DescendantNodesAndSelf().Any(n => IsWrittenNumberStop(n, maths));

    private bool IsWrittenNumberStop(SyntaxNode node, bool maths)
    {
        node = TreeReader.Unwrap(node);
        if (!IsIntNode(node))
        {
            return false;
        }

        if (node.Kind == SyntaxKind.UnaryExpression && new UnarySyntax(node) is var unary)
        {
            return unary.Operator.Kind == TokenKind.Minus && RuleEvaluator.WrittenValue(node) is not long && WrittenNumber(unary.Operand, maths) is long.MinValue;
        }

        if (node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node) is { Operator.Kind: TokenKind.LessLess or TokenKind.GreaterGreater } shift)
        {
            return WrittenNumber(shift.Right, maths) is long count
                && (count is < 0 or > LastShiftCount
                    || (maths && shift.Operator.Kind == TokenKind.LessLess && WrittenNumber(shift.Left, maths) is long shifted && Combine(TokenKind.LessLess, shifted, count, true) is null));
        }

        if (node.Kind != SyntaxKind.BinaryExpression || new BinarySyntax(node) is not { Operator.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent } binary)
        {
            return false;
        }

        return IsWrittenZeroDivision(binary, maths)
            || (WrittenNumber(binary.Left, maths) is long left && WrittenNumber(binary.Right, maths) is long right && Combine(binary.Operator.Kind, left, right, maths) is null);
    }

    private bool IsIntNode(SyntaxNode node) =>
        _types.TryGetValue(node, out AgniType? type) && type.Plain == AgniType.IntType;

    private long? WrittenNumber(SyntaxNode expression, bool maths = false)
    {
        Dictionary<SyntaxNode, long?>? known = maths ? _writtenMaths : _writtenPlain;
        if (known is null)
        {
            return WorkOutWrittenNumber(expression, maths);
        }

        if (known.TryGetValue(expression, out long? found))
        {
            return found;
        }

        long? value = WorkOutWrittenNumber(expression, maths);
        known[expression] = value;
        return value;
    }

    private long? WorkOutWrittenNumber(SyntaxNode expression, bool maths)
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

                return (unary.Operator.Kind, WrittenNumber(unary.Operand, maths)) switch
                {
                    (TokenKind.Minus, long value) when value != long.MinValue => -value,
                    (TokenKind.Tilde, long value) => ~value,
                    _ => null,
                };
            case SyntaxKind.BinaryExpression:
                var binary = new BinarySyntax(node);
                return WrittenNumber(binary.Left, maths) is long left && WrittenNumber(binary.Right, maths) is long right
                    ? Combine(binary.Operator.Kind, left, right, maths)
                    : null;
            default:
                return null;
        }
    }

    private static long? Combine(TokenKind op, long left, long right, bool maths = false)
    {
        if (maths && op == TokenKind.LessLess && right is >= 0 and <= LastShiftCount)
        {
            BigInteger exact = (BigInteger)left << (int)right;
            return exact >= long.MinValue && exact <= long.MaxValue ? (long)exact : null;
        }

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
