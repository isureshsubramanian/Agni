using System.Globalization;
using Agni.Semantics;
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

    internal static string KeepsPromiseOf(string member) => "keeps the promise of " + member;

    private static string Join(IEnumerable<SheetPromise> promises)
    {
        string[] readings = [.. promises.Select(p => p.Reading)];
        return readings.Length == 0 ? "nothing" : string.Join("; ", readings);
    }

    public static string Condition(SyntaxTree tree, SyntaxNode condition)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(condition);
        return new Reader(tree, null, null).Read(condition, inArithmetic: false);
    }

    public static string Condition(SyntaxTree tree, SyntaxNode condition, CheckedFile? checkedFile)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(condition);
        return new Reader(tree, checkedFile, null).Read(condition, inArithmetic: false);
    }

    public static string Rule(SyntaxTree tree, SyntaxNode rule, string subject)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return new Reader(tree, null, subject).Read(rule, inArithmetic: false);
    }

    public static string RuleInChain(SyntaxTree tree, SyntaxNode rule, string subject)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return new Reader(tree, null, subject).Part(rule, TokenKind.AndKeyword);
    }

    private sealed class Reader(SyntaxTree tree, CheckedFile? checkedFile, string? subject)
    {
        public string Read(SyntaxNode node, bool inArithmetic)
        {
            switch (node.Kind)
            {
                case SyntaxKind.ParenthesizedExpression:
                    SyntaxNode inner = node.ChildNodes().First();
                    string read = Read(inner, inArithmetic);
                    return inArithmetic && (inner.Kind == SyntaxKind.BinaryExpression || IsNot(inner)) ? "(" + read + ")" : read;
                case SyntaxKind.BinaryExpression:
                    return Binary(new BinarySyntax(node), inArithmetic);
                case SyntaxKind.UnaryExpression:
                    var unary = new UnarySyntax(node);
                    return unary.Operator.Kind switch
                    {
                        TokenKind.NotKeyword => "it is not true that " + Negated(unary.Operand),
                        TokenKind.Minus when unary.Operand.Kind == SyntaxKind.LiteralExpression => "-" + Single(unary.Operand),
                        _ => Code(node),
                    };
                case SyntaxKind.MatchExpression:
                    return Match(node);
                case SyntaxKind.OldExpression:
                    SyntaxNode? value = node.ChildNodes().FirstOrDefault();
                    if (value is null)
                    {
                        return Code(node);
                    }

                    string before = Read(value, inArithmetic: true);
                    bool compound = Strip(value).Kind == SyntaxKind.BinaryExpression && value.Kind != SyntaxKind.ParenthesizedExpression;
                    return (compound ? "(" + before + ")" : before) + " before the call";
                case SyntaxKind.FieldAccessExpression:
                    var field = new FieldAccessSyntax(node);
                    return "the " + tree.TextOf(field.Name) + " of " + Read(field.Target, inArithmetic: true);
                case SyntaxKind.LiteralExpression:
                case SyntaxKind.NameExpression:
                    return Single(node);
                case SyntaxKind.CallExpression when Contains(node) is { } contains:
                    return contains;
                case SyntaxKind.CallExpression when PropertyReading.Read(tree, node, n => Read(n, inArithmetic: true), checkedFile) is { } property:
                    return property;
                default:
                    return Code(node);
            }
        }

        private string Match(SyntaxNode node)
        {
            if (node.ChildNodes().FirstOrDefault(static n => SyntaxFacts.IsExpression(n.Kind)) is not { } value
                || node.ChildNode(SyntaxKind.MatchBody) is not { } body)
            {
                return Code(node);
            }

            string target = Read(value, inArithmetic: true);
            var arms = new List<string>();
            foreach (SyntaxNode arm in body.ChildNodes().Where(static n => n.Kind == SyntaxKind.MatchArm))
            {
                string? label = arm.Children[0] switch
                {
                    SyntaxToken { Kind: TokenKind.ElseKeyword } or SyntaxNode { FirstToken.Kind: TokenKind.Underscore } => "otherwise",
                    SyntaxNode pattern => "when " + target + " is " + Code(pattern),
                    _ => null,
                };
                if (label is null || arm.Children[^1] is not SyntaxNode statement)
                {
                    return Code(node);
                }

                SyntaxNode? expression = statement.ChildNodes().FirstOrDefault(static n => SyntaxFacts.IsExpression(n.Kind));
                string reading = expression is null ? Code(statement) : Read(expression, inArithmetic: false);
                arms.Add(label + ": " + reading);
            }

            return arms.Count == 0 ? Code(node) : string.Join("; ", arms);
        }

        private string? Contains(SyntaxNode node)
        {
            var call = new CallSyntax(node);
            ArgumentSyntax[] arguments = [.. call.Arguments];
            CollectionOperation operation = checkedFile?.SymbolOf(node) is FunctionSymbol function ? function.Collection : CollectionOperation.None;
            if ((checkedFile is not null && operation is not (CollectionOperation.ListContains or CollectionOperation.SetContains or CollectionOperation.MapContains))
                || call.Callee.Kind != SyntaxKind.FieldAccessExpression
                || !string.Equals(tree.TextOf(new FieldAccessSyntax(call.Callee).Name), "contains", StringComparison.Ordinal)
                || arguments is not [{ Label: null, Marker: null } item])
            {
                return null;
            }

            SyntaxNode target = new FieldAccessSyntax(call.Callee).Target;
            string verb = operation == CollectionOperation.MapContains || checkedFile?.TypeOf(target).Kind == TypeKind.Map ? " has the key " : " contains ";
            return Read(target, inArithmetic: true) + verb + Read(item.Value, inArithmetic: true);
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

            if (token.Kind == TokenKind.ValueKeyword && subject is not null)
            {
                return subject;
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
                    return Range(binary) ?? PropertyReading.Pair(tree, binary.Left, binary.Right, n => Read(n, inArithmetic: true), checkedFile) ?? Part(binary.Left, op) + " and " + Part(binary.Right, op);
                case TokenKind.OrKeyword:
                    return IsImplication(binary.Node)
                        ? "if " + Condition(new UnarySyntax(Strip(binary.Left)).Operand) + ", then " + Part(binary.Right, op)
                        : Part(binary.Left, op) + " or " + Part(binary.Right, op);
                case TokenKind.EqualEqual:
                    return IsCondition(binary.Right)
                        ? Read(binary.Left, true) + " is true exactly when " + Scoped(binary.Right)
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

        public string Part(SyntaxNode child, TokenKind parent)
        {
            SyntaxNode inner = Strip(child);
            string read = Read(inner, inArithmetic: false);
            bool group = IsNot(inner) || IsImplication(inner) || IsEquivalence(inner) || (LogicalOperator(inner) is { } op && op != parent && !IsRange(inner));
            return group ? "(" + read + ")" : read;
        }

        private string Scoped(SyntaxNode operand)
        {
            SyntaxNode inner = Strip(operand);
            string read = Read(inner, inArithmetic: false);
            bool group = (LogicalOperator(inner) is not null && !IsRange(inner)) || IsEquivalence(inner);
            return group ? "(" + read + ")" : read;
        }

        private string Negated(SyntaxNode operand)
        {
            SyntaxNode inner = Strip(operand);
            string read = Read(inner, inArithmetic: false);
            bool group = IsNot(inner) || (LogicalOperator(inner) is not null && !IsRange(inner)) || IsEquivalence(inner);
            return group ? "(" + read + ")" : read;
        }

        private string Condition(SyntaxNode operand)
        {
            SyntaxNode inner = Strip(operand);
            string read = Read(inner, inArithmetic: false);
            return IsNot(inner) || IsImplication(inner) ? "(" + read + ")" : read;
        }

        private bool IsRange(SyntaxNode node) =>
            LogicalOperator(node) == TokenKind.AndKeyword && Range(new BinarySyntax(node)) is not null;

        private static TokenKind? LogicalOperator(SyntaxNode node) =>
            node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node).Operator.Kind is TokenKind.AndKeyword or TokenKind.OrKeyword
                ? new BinarySyntax(node).Operator.Kind
                : null;

        private static bool IsNot(SyntaxNode node) =>
            node.Kind == SyntaxKind.UnaryExpression && new UnarySyntax(node).Operator.Kind == TokenKind.NotKeyword;

        private static bool IsImplication(SyntaxNode node) =>
            LogicalOperator(node) == TokenKind.OrKeyword && IsNot(Strip(new BinarySyntax(node).Left));

        private bool IsEquivalence(SyntaxNode node) =>
            node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node).Operator.Kind == TokenKind.EqualEqual
            && IsCondition(new BinarySyntax(node).Right);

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

        private bool IsCondition(SyntaxNode node)
        {
            SyntaxNode inner = Strip(node);
            if (inner.Kind == SyntaxKind.CallExpression && PropertyReading.Read(tree, inner, static _ => string.Empty, checkedFile) is not null)
            {
                return true;
            }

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
