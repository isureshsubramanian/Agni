using System.Numerics;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckRuleStops(SyntaxNode node, RangeTypeSymbol range, List<SyntaxNode> guards, Action<SyntaxToken, string, bool> stopped, bool maths = false)
    {
        node = TreeReader.Unwrap(node);
        if (RuleEvaluator.WrittenValue(node) is long)
        {
            return;
        }

        if (node.Kind == SyntaxKind.BinaryExpression)
        {
            var binary = new BinarySyntax(node);
            CheckRuleStops(binary.Left, range, guards, stopped, maths);
            List<SyntaxNode> rightGuards = [.. guards];
            if (binary.Operator.Kind == TokenKind.AndKeyword)
            {
                AddRuleGuards(binary.Left, rightGuards);
            }

            CheckRuleStops(binary.Right, range, rightGuards, stopped, maths);
            if (HasWrittenNumberStop(node, maths) || !_types.TryGetValue(node, out AgniType? type) || (type != AgniType.IntType && type != AgniType.Byte))
            {
                return;
            }

            var a = RuleBounds(binary.Left, guards);
            var b = RuleBounds(binary.Right, guards);
            if (a.Low > a.High || b.Low > b.High)
            {
                return;
            }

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
            if (safe && maths && binary.Operator.Kind == TokenKind.LessLess && LosesBits(a, b.High) is { } limit)
            {
                string left = Formatter.OneLine(_tree, binary.Left);
                string right = Formatter.OneLine(_tree, binary.Right);
                stopped(binary.Operator, a.Low == a.High ? $"{right} >= 0 and {right} <= {LastSafeShift(a.Low)}" : $"{left} >= {-limit} and {left} <= {limit - 1}", true);
            }

            if (!safe)
            {
                string guard = binary.Operator.Kind is TokenKind.Slash or TokenKind.Percent
                    ? $"{Formatter.OneLine(_tree, binary.Right)} != 0" + (binary.Operator.Kind == TokenKind.Slash && a.Low == long.MinValue ? $" and {Formatter.OneLine(_tree, binary.Left)} != -9223372036854775808" : "")
                    : binary.Operator.Kind is TokenKind.LessLess or TokenKind.GreaterGreater
                        ? $"{Formatter.OneLine(_tree, binary.Right)} >= 0 and {Formatter.OneLine(_tree, binary.Right)} <= 63"
                        : "value >= 0 and value <= 1";
                stopped(binary.Operator, guard, false);
            }
        }
        else if (node.Kind == SyntaxKind.UnaryExpression)
        {
            var unary = new UnarySyntax(node);
            CheckRuleStops(unary.Operand, range, guards, stopped, maths);
            if (unary.Operator.Kind == TokenKind.Minus && !HasWrittenNumberStop(node, maths) && _types.TryGetValue(node, out AgniType? type) && type == AgniType.IntType
                && RuleBounds(unary.Operand, guards).Low == long.MinValue && !RuleExcludes(unary.Operand, long.MinValue, guards))
            {
                stopped(unary.Operator, "value != -9223372036854775808", false);
            }
        }
        else if (node.Kind == SyntaxKind.IfExpression)
        {
            var conditional = new IfSyntax(node);
            foreach (var (condition, body) in conditional.Branches)
            {
                CheckRuleStops(condition, range, guards, stopped, maths);
                List<SyntaxNode> branchGuards = [.. guards];
                AddRuleGuards(condition, branchGuards);
                CheckRuleStops(body, range, branchGuards, stopped, maths);
            }

            if (conditional.ElseBody is { } otherwise) CheckRuleStops(otherwise, range, guards, stopped, maths);
        }
        else
        {
            foreach (SyntaxNode child in node.ChildNodes())
            {
                CheckRuleStops(child, range, guards, stopped, maths);
            }

            if (EmptyLookGuard(node, guards) is { } look)
            {
                stopped(look.Name, look.Guard, false);
            }
        }
    }

    private void CheckRuleStopsOnce(RangeTypeSymbol range)
    {
        var stops = new List<(TextSpan Span, string Reason, string? Instead, string? Guard)>();
        CheckRuleStops(range.Rule, range, [], (operation, guard, bitsLost) =>
            stops.Add(operation.Kind == TokenKind.Name
                ? (operation.Span, "look for an empty text in .split() or .replace() and stop the program", guard.Length > 0 ? null : "write the text to look for in quotes, such as \",\"", guard.Length > 0 ? guard : null)
                : (operation.Span, bitsLost ? "lose bits in a '<<' and stop the program" : operation.Kind is TokenKind.LessLess or TokenKind.GreaterGreater ? "use a shift count outside 0 to 63 and stop the program" : "overflow or divide by zero and stop the program", null, guard)), maths: true);
        foreach (SyntaxNode node in range.Rule.DescendantNodesAndSelf())
        {
            (string Reason, string Instead)? found = node.Kind switch
            {
                SyntaxKind.IndexExpression when TreeReader.FirstExpression(node) is { } indexed && _types.TryGetValue(indexed, out AgniType? indexedType) && TextMethods.IsText(indexedType)
                    => ("go past the end of a text when reading a character or a part, and stop the program", "use starts_with, ends_with or contains, which never stop"),
                SyntaxKind.IndexExpression => ("go past the end of a list or miss a key when indexing or slicing, and stop the program", "read the item with .get(i), which gives an absent value instead of stopping"),
                SyntaxKind.QuantifierExpression => ("run for a very long time in a forall or exists, which a rule cannot use", "write the rule without forall or exists"),
                SyntaxKind.CallExpression when _symbols.TryGetValue(node, out Symbol? symbol) && ReferenceEquals(symbol, BuiltIns.Round)
                    => ("overflow when rounding a Float to Int and stop the program", "check that the Float is in range earlier in the rule, joined with 'and'"),
                SyntaxKind.CallExpression when _symbols.TryGetValue(node, out Symbol? symbol) && ReferenceEquals(symbol, BuiltIns.Unwrap)
                    => ("find no value in .unwrap() and stop the program", "handle the absent value instead of calling .unwrap()"),
                _ => null,
            };
            if (found is { } stop)
            {
                TextSpan span = node.Kind == SyntaxKind.IndexExpression && node.ChildToken(TokenKind.OpenBracket) is { } open ? open.Span : node.Span;
                stops.Add((span, stop.Reason, stop.Instead, null));
            }
        }

        if (stops.Count == 0)
        {
            return;
        }

        stops.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
        string[] guards = [.. stops.Select(s => s.Guard).OfType<string>().Distinct(StringComparer.Ordinal)];
        string[] reasons = [.. stops.Select(s => s.Reason).Distinct(StringComparer.Ordinal)];
        string[] insteads = [.. stops.Select(s => s.Instead).OfType<string>().Distinct(StringComparer.Ordinal)];
        string where = stops.Count == 1 ? $"This operation in the rule of {range.Name} could" : $"The rule of {range.Name} could stop the program in {stops.Count} places (the first is marked): it could";
        string ways = string.Join("; or ", reasons);
        string guardText = string.Join(" and ", guards);
        string instead = insteads.Length > 0 ? "; " + string.Join("; ", insteads) : "";
        string message = guards.Length > 0
            ? $"{where} {ways}{instead}. Add an earlier guard, as in '{guardText} and ({range.RuleText})'."
            : $"{where} {ways}{instead}.";
        IReadOnlyList<SuggestedFix>? fixes = guards.Length > 0
            ? [new SuggestedFix("Add a guard before the rule", [new TextEdit(Location(range.Rule.Span), $"{guardText} and ({range.RuleText})")], isMachineSafe: false)]
            : null;
        Report(DiagnosticCodes.RangeRuleMayStop, stops[0].Span, message, fixes: fixes);
    }

    private static BigInteger? LosesBits((BigInteger Low, BigInteger High) value, BigInteger count)
    {
        BigInteger limit = BigInteger.One << (63 - (int)count);
        return value.Low < -limit || value.High > limit - 1 ? limit : null;
    }

    private static int LastSafeShift(BigInteger value)
    {
        int count = 0;
        while (count < 63 && LosesBits((value, value), count + 1) is null)
        {
            count++;
        }

        return count;
    }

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

    private bool SameRuleValue(SyntaxNode a, SyntaxNode b)
    {
        a = TreeReader.Unwrap(a);
        b = TreeReader.Unwrap(b);
        if (RuleEvaluator.WrittenValue(a) is long x && RuleEvaluator.WrittenValue(b) is long y)
        {
            return x == y;
        }

        if (a.Kind != b.Kind)
        {
            return false;
        }

        switch (a.Kind)
        {
            case SyntaxKind.NameExpression:
                return _symbols.TryGetValue(a, out Symbol? first) && _symbols.TryGetValue(b, out Symbol? second)
                    && (ReferenceEquals(first, second) || (_ruleValues is { } values && values.Contains(first) && values.Contains(second)));
            case SyntaxKind.BinaryExpression:
                var left = new BinarySyntax(a);
                var right = new BinarySyntax(b);
                return left.Operator.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star
                    && left.Operator.Kind == right.Operator.Kind
                    && SameRuleValue(left.Left, right.Left) && SameRuleValue(left.Right, right.Right);
            case SyntaxKind.UnaryExpression:
                var one = new UnarySyntax(a);
                var other = new UnarySyntax(b);
                return one.Operator.Kind == TokenKind.Minus && other.Operator.Kind == TokenKind.Minus && SameRuleValue(one.Operand, other.Operand);
            case SyntaxKind.CallExpression:
                return RuleToIntTarget(a) is { } p && RuleToIntTarget(b) is { } q && SameRuleValue(p, q);
            default:
                return false;
        }
    }

    private SyntaxNode? RuleToIntTarget(SyntaxNode call)
    {
        call = TreeReader.Unwrap(call);
        if (call.Kind != SyntaxKind.CallExpression || !_symbols.TryGetValue(call, out Symbol? symbol) || !ReferenceEquals(symbol, BuiltIns.ToInt))
        {
            return null;
        }

        var syntax = new CallSyntax(call);
        return syntax.Callee.Kind == SyntaxKind.FieldAccessExpression && !syntax.Arguments.Any() ? new FieldAccessSyntax(syntax.Callee).Target : null;
    }

    private bool RuleExcludes(SyntaxNode node, long number, List<SyntaxNode> guards) =>
        guards.Any(g => g.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(g) is var b
            && b.Operator.Kind == TokenKind.BangEqual
            && ((SameRuleValue(node, b.Left) && RuleEvaluator.WrittenValue(b.Right) is long r && r == number)
                || (SameRuleValue(node, b.Right) && RuleEvaluator.WrittenValue(b.Left) is long l && l == number)));

    private (BigInteger Low, BigInteger High) RuleBounds(SyntaxNode node, List<SyntaxNode> guards)
    {
        node = TreeReader.Unwrap(node);
        if (RuleEvaluator.WrittenValue(node) is long written)
        {
            return (written, written);
        }

        var (low, high) = RuleShapeBounds(node, guards);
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

    private (BigInteger Low, BigInteger High) RuleShapeBounds(SyntaxNode node, List<SyntaxNode> guards)
    {
        BigInteger min = long.MinValue;
        BigInteger max = long.MaxValue;
        if (_types.TryGetValue(node, out AgniType? type) && type == AgniType.Byte)
        {
            min = 0;
            max = 255;
        }
        else if (type != AgniType.IntType)
        {
            return (min, max);
        }

        BigInteger low = min;
        BigInteger high = max;
        if (node.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(node) is var binary
            && binary.Operator.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star)
        {
            var a = RuleBounds(binary.Left, guards);
            var b = RuleBounds(binary.Right, guards);
            BigInteger[] ends = binary.Operator.Kind switch
            {
                TokenKind.Plus => [a.Low + b.Low, a.High + b.High],
                TokenKind.Minus => [a.Low - b.High, a.High - b.Low],
                _ => [a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High],
            };
            low = ends.Min();
            high = ends.Max();
        }
        else if (node.Kind == SyntaxKind.UnaryExpression && new UnarySyntax(node) is var unary && unary.Operator.Kind == TokenKind.Minus)
        {
            var a = RuleBounds(unary.Operand, guards);
            low = -a.High;
            high = -a.Low;
        }
        else if (RuleToIntTarget(node) is { } target)
        {
            var a = RuleBounds(target, guards);
            low = BigInteger.Max(a.Low, 0);
            high = BigInteger.Min(a.High, 255);
        }

        return low < min || high > max || low > high ? (min, max) : (low, high);
    }
}
