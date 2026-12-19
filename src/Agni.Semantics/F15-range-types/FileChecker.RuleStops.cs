using System.Numerics;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckRuleStops(SyntaxNode node, RangeTypeSymbol range, List<SyntaxNode> guards, Action<SyntaxToken, string>? stopped = null)
    {
        node = TreeReader.Unwrap(node);
        if (RuleEvaluator.WrittenValue(node) is long)
        {
            return;
        }

        if (node.Kind == SyntaxKind.BinaryExpression)
        {
            var binary = new BinarySyntax(node);
            CheckRuleStops(binary.Left, range, guards, stopped);
            List<SyntaxNode> rightGuards = [.. guards];
            if (binary.Operator.Kind == TokenKind.AndKeyword)
            {
                AddRuleGuards(binary.Left, rightGuards);
            }

            CheckRuleStops(binary.Right, range, rightGuards, stopped);
            if (!_types.TryGetValue(node, out AgniType? type) || (type != AgniType.IntType && type != AgniType.Byte))
            {
                return;
            }

            var a = RuleBounds(binary.Left, guards);
            var b = RuleBounds(binary.Right, guards);
            BigInteger min = type == AgniType.Byte ? 0 : long.MinValue;
            BigInteger max = type == AgniType.Byte ? 255 : long.MaxValue;
            bool safe = binary.Operator.Kind switch
            {
                TokenKind.Plus => a.Low + b.Low >= min && a.High + b.High <= max,
                TokenKind.Minus => a.Low - b.High >= min && a.High - b.Low <= max,
                TokenKind.Star => new[] { a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High }.All(n => n >= min && n <= max),
                TokenKind.Percent => b.Low > 0 || b.High < 0 || RuleExcludes(binary.Right, 0, guards),
                TokenKind.LessLess or TokenKind.GreaterGreater => b.Low >= 0 && b.High <= 63,
                TokenKind.Slash => (b.Low > 0 || b.High < 0 || RuleExcludes(binary.Right, 0, guards))
                    && (a.Low > long.MinValue || b.Low > -1 || b.High < -1 || RuleExcludes(binary.Left, long.MinValue, guards) || RuleExcludes(binary.Right, -1, guards)),
                _ => true,
            };
            if (!safe)
            {
                string guard = binary.Operator.Kind is TokenKind.Slash or TokenKind.Percent
                    ? $"{Formatter.OneLine(_tree, binary.Right)} != 0" + (binary.Operator.Kind == TokenKind.Slash && a.Low == long.MinValue ? $" and {Formatter.OneLine(_tree, binary.Left)} != -9223372036854775808" : "")
                    : binary.Operator.Kind is TokenKind.LessLess or TokenKind.GreaterGreater
                        ? $"{Formatter.OneLine(_tree, binary.Right)} >= 0 and {Formatter.OneLine(_tree, binary.Right)} <= 63"
                        : "value >= 0 and value <= 1";
                if (stopped is null) ReportRuleStop(binary.Operator, range, guard);
                else stopped(binary.Operator, guard);
            }
        }
        else if (node.Kind == SyntaxKind.UnaryExpression)
        {
            var unary = new UnarySyntax(node);
            CheckRuleStops(unary.Operand, range, guards, stopped);
            if (unary.Operator.Kind == TokenKind.Minus && _types.TryGetValue(node, out AgniType? type) && type == AgniType.IntType
                && RuleBounds(unary.Operand, guards).Low == long.MinValue && !RuleExcludes(unary.Operand, long.MinValue, guards))
            {
                if (stopped is null) ReportRuleStop(unary.Operator, range, "value != -9223372036854775808");
                else stopped(unary.Operator, "value != -9223372036854775808");
            }
        }
        else if (node.Kind == SyntaxKind.IfExpression)
        {
            var conditional = new IfSyntax(node);
            foreach (var (condition, body) in conditional.Branches)
            {
                CheckRuleStops(condition, range, guards, stopped);
                List<SyntaxNode> branchGuards = [.. guards];
                AddRuleGuards(condition, branchGuards);
                CheckRuleStops(body, range, branchGuards, stopped);
            }

            if (conditional.ElseBody is { } otherwise) CheckRuleStops(otherwise, range, guards, stopped);
        }
        else
        {
            foreach (SyntaxNode child in node.ChildNodes())
            {
                CheckRuleStops(child, range, guards, stopped);
            }
        }
    }

    private void ReportRuleStop(SyntaxToken operation, RangeTypeSymbol range, string guard) =>
        Report(DiagnosticCodes.RangeRuleMayStop, operation.Span,
            $"This operation in the rule of {range.Name} could { (operation.Kind is TokenKind.LessLess or TokenKind.GreaterGreater ? "use an out-of-range shift count" : "overflow or divide by zero") } and stop the program. Add an earlier guard, as in '{guard} and ({range.RuleText})'.",
            fixes: [new SuggestedFix("Add a guard before the rule", [new TextEdit(Location(range.Rule.Span), $"{guard} and ({range.RuleText})")], isMachineSafe: false)]);

    private static void AddRuleGuards(SyntaxNode node, List<SyntaxNode> guards)
    {
        node = TreeReader.Unwrap(node);
        if (node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node).Operator.Kind == TokenKind.AndKeyword)
        {
            var binary = new BinarySyntax(node);
            AddRuleGuards(binary.Left, guards);
            AddRuleGuards(binary.Right, guards);
        }
        else
        {
            guards.Add(node);
        }
    }

    private bool SameRuleValue(SyntaxNode a, SyntaxNode b) =>
        TreeReader.Unwrap(a).Kind == SyntaxKind.NameExpression && TreeReader.Unwrap(b).Kind == SyntaxKind.NameExpression
        && _symbols.TryGetValue(TreeReader.Unwrap(a), out Symbol? x) && _symbols.TryGetValue(TreeReader.Unwrap(b), out Symbol? y)
        && ReferenceEquals(x, y);

    private bool RuleExcludes(SyntaxNode node, long number, List<SyntaxNode> guards) =>
        guards.Any(g => g.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(g) is var b
            && b.Operator.Kind == TokenKind.BangEqual
            && ((SameRuleValue(node, b.Left) && RuleEvaluator.WrittenValue(b.Right) is long r && r == number)
                || (SameRuleValue(node, b.Right) && RuleEvaluator.WrittenValue(b.Left) is long l && l == number)));

    private (BigInteger Low, BigInteger High) RuleBounds(SyntaxNode node, List<SyntaxNode> guards)
    {
        if (RuleEvaluator.WrittenValue(node) is long written)
        {
            return (written, written);
        }

        BigInteger low = long.MinValue;
        BigInteger high = long.MaxValue;
        foreach (SyntaxNode guard in guards)
        {
            if (guard.Kind != SyntaxKind.BinaryExpression)
            {
                continue;
            }

            var b = new BinarySyntax(guard);
            if (!SameRuleValue(node, b.Left) || RuleEvaluator.WrittenValue(b.Right) is not long bound)
            {
                continue;
            }

            switch (b.Operator.Kind)
            {
                case TokenKind.Greater: low = BigInteger.Max(low, (BigInteger)bound + 1); break;
                case TokenKind.GreaterEqual: low = BigInteger.Max(low, bound); break;
                case TokenKind.Less: high = BigInteger.Min(high, (BigInteger)bound - 1); break;
                case TokenKind.LessEqual: high = BigInteger.Min(high, bound); break;
                case TokenKind.EqualEqual: low = BigInteger.Max(low, bound); high = BigInteger.Min(high, bound); break;
            }
        }

        return (low, high);
    }
}
