using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static bool IsWrittenWholeNumber(SyntaxNode value)
    {
        SyntaxNode current = value;
        bool negated = false;
        while (true)
        {
            if (current.Kind == SyntaxKind.ParenthesizedExpression && TreeReader.FirstExpression(current) is { } inner)
            {
                current = inner;
                continue;
            }

            if (current.Kind == SyntaxKind.UnaryExpression && !negated)
            {
                var unary = new UnarySyntax(current);
                if (unary.Operator.Kind == TokenKind.Minus && unary.Operand.Kind == SyntaxKind.LiteralExpression)
                {
                    negated = true;
                    current = unary.Operand;
                    continue;
                }
            }

            return current.Kind == SyntaxKind.LiteralExpression
                && current.ChildTokens().FirstOrDefault() is { Kind: TokenKind.IntegerLiteral, IsMissing: false } number
                && !number.Token.IsMalformed;
        }
    }

    private bool TryTakeByteLiteral(SyntaxNode value)
    {
        List<SyntaxNode> chain = [];
        SyntaxNode current = value;
        bool negated = false;
        while (true)
        {
            chain.Add(current);
            if (current.Kind == SyntaxKind.ParenthesizedExpression && TreeReader.FirstExpression(current) is { } inner)
            {
                current = inner;
                continue;
            }

            if (current.Kind == SyntaxKind.UnaryExpression && !negated)
            {
                var unary = new UnarySyntax(current);
                if (unary.Operator.Kind == TokenKind.Minus && unary.Operand.Kind == SyntaxKind.LiteralExpression)
                {
                    negated = true;
                    current = unary.Operand;
                    continue;
                }
            }

            break;
        }

        if (current.Kind != SyntaxKind.LiteralExpression
            || current.ChildTokens().FirstOrDefault() is not { Kind: TokenKind.IntegerLiteral, IsMissing: false } number
            || number.Token.IsMalformed)
        {
            return false;
        }

        Int128 amount = number.Token.IntegerValue;
        if (negated)
        {
            amount = -amount;
        }

        if (!CheckByteAmount(value, amount))
        {
            return true;
        }

        foreach (SyntaxNode node in chain)
        {
            _types[node] = AgniType.Byte;
        }

        _types[current] = AgniType.Byte;
        return true;
    }

    private bool CheckByteAmount(SyntaxNode node, Int128 amount)
    {
        if (amount >= byte.MinValue && amount <= byte.MaxValue)
        {
            return true;
        }

        Report(
            DiagnosticCodes.NumberDoesNotFitByte,
            node.Span,
            $"The number {amount} does not fit in a Byte. A Byte holds a whole number from 0 to 255.");
        return false;
    }

    private void TakeByteLiteralInComparison(SyntaxNode left, ref AgniType leftType, SyntaxNode right, ref AgniType rightType)
    {
        if (leftType == AgniType.Byte && rightType == AgniType.IntType && TryTakeByteLiteral(right))
        {
            rightType = _types.TryGetValue(right, out AgniType? taken) && taken == AgniType.Byte ? AgniType.Byte : AgniType.Error;
        }
        else if (rightType == AgniType.Byte && leftType == AgniType.IntType && TryTakeByteLiteral(left))
        {
            leftType = _types.TryGetValue(left, out AgniType? taken) && taken == AgniType.Byte ? AgniType.Byte : AgniType.Error;
        }
    }
}
