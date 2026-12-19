using System.Globalization;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class PlainReading
{
    public static string Function(IReadOnlyList<SheetPromise> promises)
    {
        ArgumentNullException.ThrowIfNull(promises);
        string needs = Join(promises.Where(p => p.Kind == "requires"));
        string guarantees = Join(promises.Where(p => p.Kind == "ensures"));
        return $"Needs: {needs}. Guarantees: {guarantees}.";
    }

    private static string Join(IEnumerable<SheetPromise> promises)
    {
        string[] readings = [.. promises.Select(p => p.Reading)];
        return readings.Length == 0 ? "nothing" : string.Join("; ", readings);
    }

    public static string Condition(SyntaxTree tree, SyntaxNode condition)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(condition);
        return new Reader(tree).Read(condition, inArithmetic: false);
    }

    private sealed class Reader(SyntaxTree tree)
    {
        public string Read(SyntaxNode node, bool inArithmetic)
        {
            switch (node.Kind)
            {
                case SyntaxKind.ParenthesizedExpression:
                    SyntaxNode inner = node.ChildNodes().First();
                    string read = Read(inner, inArithmetic);
                    return inArithmetic && inner.Kind == SyntaxKind.BinaryExpression ? "(" + read + ")" : read;
                case SyntaxKind.BinaryExpression:
                    return Binary(new BinarySyntax(node), inArithmetic);
                case SyntaxKind.UnaryExpression:
                    var unary = new UnarySyntax(node);
                    return unary.Operator.Kind switch
                    {
                        TokenKind.NotKeyword => "it is not true that " + Read(unary.Operand, inArithmetic: false),
                        TokenKind.Minus when unary.Operand.Kind == SyntaxKind.LiteralExpression => "-" + Single(unary.Operand),
                        _ => Code(node),
                    };
                case SyntaxKind.OldExpression:
                    SyntaxNode? value = node.ChildNodes().FirstOrDefault();
                    return value is null ? Code(node) : Read(value, inArithmetic: true) + " before the call";
                case SyntaxKind.FieldAccessExpression:
                    var field = new FieldAccessSyntax(node);
                    return "the " + tree.TextOf(field.Name) + " of " + Read(field.Target, inArithmetic: true);
                case SyntaxKind.LiteralExpression:
                case SyntaxKind.NameExpression:
                    return Single(node);
                default:
                    return Code(node);
            }
        }

        private string Single(SyntaxNode node)
        {
            SyntaxToken[] tokens = [.. node.ChildTokens()];
            if (tokens.Length != 1)
            {
                return Code(node);
            }

            SyntaxToken token = tokens[0];
            if (token.Kind == TokenKind.ResultKeyword)
            {
                return "the result";
            }

            if (token.Kind == TokenKind.IntegerLiteral)
            {
                string text = tree.TextOf(token);
                bool plainDigits = text.All(c => char.IsAsciiDigit(c) || c == '_');
                return plainDigits && token.Token.IntegerValue <= long.MaxValue
                    ? ((long)token.Token.IntegerValue).ToString("N0", CultureInfo.InvariantCulture)
                    : text;
            }

            return tree.TextOf(token);
        }

        private string Binary(BinarySyntax binary, bool inArithmetic)
        {
            TokenKind op = binary.Operator.Kind;
            switch (op)
            {
                case TokenKind.AndKeyword:
                    return Range(binary) ?? Read(binary.Left, false) + " and " + Read(binary.Right, false);
                case TokenKind.OrKeyword:
                    return Strip(binary.Left) is { Kind: SyntaxKind.UnaryExpression } left
                        && new UnarySyntax(left).Operator.Kind == TokenKind.NotKeyword
                        ? "if " + Read(new UnarySyntax(left).Operand, false) + ", then " + Read(binary.Right, false)
                        : Read(binary.Left, false) + " or " + Read(binary.Right, false);
                case TokenKind.EqualEqual:
                    return IsCondition(binary.Right)
                        ? Read(binary.Left, true) + " is true exactly when " + Read(binary.Right, false)
                        : Read(binary.Left, true) + " is " + Read(binary.Right, true);
                case TokenKind.BangEqual:
                    return Read(binary.Left, true) + " is not " + Read(binary.Right, true);
                case TokenKind.Less:
                    return Read(binary.Left, true) + " is less than " + Read(binary.Right, true);
                case TokenKind.LessEqual:
                    return Read(binary.Left, true) + " is at most " + Read(binary.Right, true);
                case TokenKind.Greater:
                    return Read(binary.Left, true) + " is more than " + Read(binary.Right, true);
                case TokenKind.GreaterEqual:
                    return Read(binary.Left, true) + " is at least " + Read(binary.Right, true);
                case TokenKind.Plus:
                    return Read(binary.Left, true) + " plus " + Read(binary.Right, true);
                case TokenKind.Minus:
                    return Read(binary.Left, true) + " minus " + Read(binary.Right, true);
                case TokenKind.Star:
                    return Read(binary.Left, true) + " times " + Read(binary.Right, true);
                case TokenKind.Slash:
                    return Read(binary.Left, true) + " divided by " + Read(binary.Right, true);
                case TokenKind.Percent:
                    return "the remainder of " + Read(binary.Left, true) + " divided by " + Read(binary.Right, true);
                default:
                    return inArithmetic ? "(" + Code(binary.Node) + ")" : Code(binary.Node);
            }
        }

        private string? Range(BinarySyntax both)
        {
            if (Compare(both.Left) is not { } first || Compare(both.Right) is not { } second
                || second.Operator.Kind != TokenKind.LessEqual)
            {
                return null;
            }

            SyntaxNode subject = second.Left;
            SyntaxNode? low = first.Operator.Kind switch
            {
                TokenKind.GreaterEqual when Same(first.Left, subject) => first.Right,
                TokenKind.LessEqual when Same(first.Right, subject) => first.Left,
                _ => null,
            };
            return low is null ? null : Read(subject, true) + " is from " + Read(low, true) + " to " + Read(second.Right, true);
        }

        private bool Same(SyntaxNode a, SyntaxNode b) => string.Equals(Code(a), Code(b), StringComparison.Ordinal);

        private static BinarySyntax? Compare(SyntaxNode node) =>
            Strip(node) is { Kind: SyntaxKind.BinaryExpression } compare ? new BinarySyntax(compare) : null;

        private static SyntaxNode Strip(SyntaxNode node)
        {
            SyntaxNode current = node;
            while (current.Kind == SyntaxKind.ParenthesizedExpression)
            {
                current = current.ChildNodes().First();
            }

            return current;
        }

        private static bool IsCondition(SyntaxNode node)
        {
            SyntaxNode inner = Strip(node);
            if (inner.Kind == SyntaxKind.UnaryExpression)
            {
                return new UnarySyntax(inner).Operator.Kind == TokenKind.NotKeyword;
            }

            return inner.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(inner).Operator.Kind is
                TokenKind.AndKeyword or TokenKind.OrKeyword or TokenKind.EqualEqual or TokenKind.BangEqual
                or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual;
        }

        private string Code(SyntaxNode node) => Formatter.OneLine(tree, node);
    }
}
