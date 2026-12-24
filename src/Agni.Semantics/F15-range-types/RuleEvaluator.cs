using System.Text;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class RuleEvaluator
{
    private const int StepBudget = 20_000;

    private const int DepthLimit = 40;

    private readonly IReadOnlyDictionary<SyntaxNode, Symbol> _symbols;
    private readonly IReadOnlyDictionary<SyntaxNode, AgniType> _types;
    private int _steps;

    public RuleEvaluator(IReadOnlyDictionary<SyntaxNode, Symbol> symbols, IReadOnlyDictionary<SyntaxNode, AgniType> types)
    {
        _symbols = symbols;
        _types = types;
    }

    public static object? WrittenValue(SyntaxNode value)
    {
        SyntaxNode current = TreeReader.Unwrap(value);
        bool negated = false;
        if (current.Kind == SyntaxKind.UnaryExpression)
        {
            var unary = new UnarySyntax(current);
            if (unary.Operator.Kind != TokenKind.Minus)
            {
                return null;
            }

            negated = true;
            current = TreeReader.Unwrap(unary.Operand);
        }

        if (current.Kind != SyntaxKind.LiteralExpression || current.ChildTokens().FirstOrDefault() is not { IsMissing: false } token || token.Token.IsMalformed)
        {
            return null;
        }

        switch (token.Kind)
        {
            case TokenKind.IntegerLiteral:
                ulong whole = token.Token.IntegerValue;
                if (whole > (ulong)long.MaxValue + (negated ? 1UL : 0UL))
                {
                    return null;
                }

                return negated ? unchecked(-(long)whole) : (long)whole;
            case TokenKind.FloatLiteral:
                return negated ? -token.Token.FloatValue : token.Token.FloatValue;
            case TokenKind.TextLiteral when !negated && token.Token.TextValue is { } text:
                return text;
            default:
                return null;
        }
    }

    public bool? Holds(SyntaxNode rule, ParameterSymbol value, object written)
    {
        _steps = 0;
        var environment = new Dictionary<Symbol, object>(ReferenceEqualityComparer.Instance) { [value] = written };
        return Evaluate(rule, environment, 0) as bool?;
    }

    private object? Evaluate(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        if (++_steps > StepBudget || depth > DepthLimit)
        {
            return null;
        }

        switch (node.Kind)
        {
            case SyntaxKind.ParenthesizedExpression:
                return TreeReader.FirstExpression(node) is { } inner ? Evaluate(inner, environment, depth) : null;
            case SyntaxKind.LiteralExpression:
                return LiteralOf(node);
            case SyntaxKind.TextExpression:
                return EvaluateText(node, environment, depth);
            case SyntaxKind.NameExpression:
                return _symbols.TryGetValue(node, out Symbol? symbol) && environment.TryGetValue(symbol, out object? found) ? found : null;
            case SyntaxKind.FieldAccessExpression:
                return EvaluateField(node, environment, depth);
            case SyntaxKind.UnaryExpression:
                return EvaluateUnary(node, environment, depth);
            case SyntaxKind.BinaryExpression:
                return EvaluateBinary(node, environment, depth);
            case SyntaxKind.CallExpression:
                return EvaluateCall(node, environment, depth);
            default:
                return null;
        }
    }

    private long? EvaluateField(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        if (!_symbols.ContainsKey(node) && _types.TryGetValue(node, out AgniType? type) && type == AgniType.IntType
            && TreeReader.FirstExpression(node) is { } target && Evaluate(target, environment, depth + 1) is string text)
        {
            return AgniText.Length(text);
        }

        return null;
    }

    private string? EvaluateText(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        var builder = new StringBuilder();
        foreach (SyntaxElement child in node.Children)
        {
            if (child is SyntaxToken { Kind: TokenKind.TextStart or TokenKind.TextMiddle or TokenKind.TextEnd, IsMissing: false } piece)
            {
                builder.Append(piece.Token.TextValue);
            }
            else if (child is SyntaxNode { Kind: SyntaxKind.TextHole } hole)
            {
                if (TreeReader.FirstExpression(hole) is not { } inserted)
                {
                    return null;
                }

                string? part = Evaluate(inserted, environment, depth + 1) switch
                {
                    string text => text,
                    long whole when IsByte(inserted) => AgniText.OfByte((byte)whole),
                    long whole => AgniText.OfInt(whole),
                    double real => AgniText.OfFloat(real),
                    bool flag => AgniText.OfBool(flag),
                    _ => null,
                };
                if (part is null)
                {
                    return null;
                }

                builder.Append(part);
            }

            if (builder.Length > 100_000)
            {
                return null;
            }
        }

        return builder.ToString();
    }

    private static object? LiteralOf(SyntaxNode node)
    {
        if (node.ChildTokens().FirstOrDefault() is not { IsMissing: false } token || token.Token.IsMalformed)
        {
            return null;
        }

        return token.Kind switch
        {
            TokenKind.TrueKeyword => true,
            TokenKind.FalseKeyword => false,
            _ => WrittenValue(node),
        };
    }

    private object? EvaluateUnary(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        var unary = new UnarySyntax(node);
        object? operand = Evaluate(unary.Operand, environment, depth + 1);
        return (unary.Operator.Kind, operand) switch
        {
            (TokenKind.NotKeyword, bool flag) => !flag,
            (TokenKind.Minus, long number) when number != long.MinValue && !IsByte(node) => -number,
            (TokenKind.Minus, double number) => -number,
            _ => null,
        };
    }

    private object? EvaluateBinary(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        var binary = new BinarySyntax(node);
        TokenKind op = binary.Operator.Kind;
        object? left = Evaluate(binary.Left, environment, depth + 1);
        if (op == TokenKind.AndKeyword && left is false)
        {
            return false;
        }

        if (op == TokenKind.OrKeyword && left is true)
        {
            return true;
        }

        object? right = Evaluate(binary.Right, environment, depth + 1);
        if (left is null || right is null)
        {
            return null;
        }

        return (left, right) switch
        {
            (bool a, bool b) => Logic(op, a, b),
            (long a, long b) => Whole(op, a, b, IsByte(node)),
            (double a, double b) => Fraction(op, a, b),
            (string a, string b) => Words(op, a, b),
            _ => null,
        };
    }

    private bool IsByte(SyntaxNode node) =>
        _types.TryGetValue(node, out AgniType? type) && type == AgniType.Byte;

    private static object? Logic(TokenKind op, bool a, bool b) => op switch
    {
        TokenKind.AndKeyword => a && b,
        TokenKind.OrKeyword => a || b,
        TokenKind.EqualEqual => a == b,
        TokenKind.BangEqual => a != b,
        _ => null,
    };

    private static object? Words(TokenKind op, string a, string b) => op switch
    {
        TokenKind.EqualEqual => string.Equals(a, b, StringComparison.Ordinal),
        TokenKind.BangEqual => !string.Equals(a, b, StringComparison.Ordinal),
        _ => null,
    };

    private static object? Whole(TokenKind op, long a, long b, bool isByte)
    {
        switch (op)
        {
            case TokenKind.EqualEqual:
                return a == b;
            case TokenKind.BangEqual:
                return a != b;
            case TokenKind.Less:
                return a < b;
            case TokenKind.LessEqual:
                return a <= b;
            case TokenKind.Greater:
                return a > b;
            case TokenKind.GreaterEqual:
                return a >= b;
        }

        if (isByte)
        {
            return null;
        }

        try
        {
            return op switch
            {
                TokenKind.Plus => checked(a + b),
                TokenKind.Minus => checked(a - b),
                TokenKind.Star => checked(a * b),
                TokenKind.Slash when b != 0 && !(a == long.MinValue && b == -1) => a / b,
                TokenKind.Percent when b != 0 && !(a == long.MinValue && b == -1) => a % b,
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static object? Fraction(TokenKind op, double a, double b) => op switch
    {
        TokenKind.EqualEqual => a == b,
        TokenKind.BangEqual => a != b,
        TokenKind.Less => a < b,
        TokenKind.LessEqual => a <= b,
        TokenKind.Greater => a > b,
        TokenKind.GreaterEqual => a >= b,
        TokenKind.Plus => a + b,
        TokenKind.Minus => a - b,
        TokenKind.Star => a * b,
        TokenKind.Slash when b != 0 => a / b,
        _ => null,
    };

    private object? EvaluateCall(SyntaxNode node, Dictionary<Symbol, object> environment, int depth)
    {
        if (!_symbols.TryGetValue(node, out Symbol? called) || called is not FunctionSymbol function
            || (_types.TryGetValue(node, out AgniType? callType) && callType.IsError))
        {
            return null;
        }

        if (function.IsBuiltIn)
        {
            return EvaluateBuiltInCall(node, function, environment, depth);
        }

        if (function.Foreign is not null || function.IsAsync || function.IsGeneric
            || function.Declaration is not { Kind: SyntaxKind.FunctionDeclaration } declaration)
        {
            return null;
        }

        var syntax = new FunctionSyntax(declaration);
        if (syntax.Promises.Any() || syntax.IsMutating || function.ReturnType.Kind == TypeKind.Range)
        {
            return null;
        }

        ArgumentSyntax[] arguments = [.. new CallSyntax(node).Arguments];
        if (arguments.Length != function.Parameters.Count)
        {
            return null;
        }

        var inner = new Dictionary<Symbol, object>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < arguments.Length; i++)
        {
            ParameterSymbol parameter = function.Parameters[i];
            if (arguments[i].Marker is not null || parameter.Type.Kind == TypeKind.Range || parameter.Marker != ParameterMarker.None)
            {
                return null;
            }

            object? given = Evaluate(arguments[i].Value, environment, depth + 1);
            if (given is null)
            {
                return null;
            }

            inner[parameter] = given;
        }

        SyntaxNode[] statements = [.. TreeReader.Statements(syntax.Body)];
        if (statements.Length != 1 || statements[0].Kind != SyntaxKind.ReturnStatement || TreeReader.FirstExpression(statements[0]) is not { } returned)
        {
            return null;
        }

        return Evaluate(returned, inner, depth + 1);
    }

    private object? EvaluateBuiltInCall(SyntaxNode node, FunctionSymbol function, Dictionary<Symbol, object> environment, int depth)
    {
        ArgumentSyntax[] arguments = [.. new CallSyntax(node).Arguments];
        if (function == BuiltIns.CompareText)
        {
            return arguments.Length == 2
                && Evaluate(arguments[0].Value, environment, depth + 1) is string first
                && Evaluate(arguments[1].Value, environment, depth + 1) is string second
                ? AgniText.Compare(first, second)
                : null;
        }

        if (node.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.FieldAccessExpression } callee
            || TreeReader.FirstExpression(callee) is not { } receiver)
        {
            return null;
        }

        object? target = Evaluate(receiver, environment, depth + 1);
        if (function == TextMethods.Contains || function == TextMethods.StartsWith || function == TextMethods.EndsWith)
        {
            if (target is not string text || arguments.Length != 1 || Evaluate(arguments[0].Value, environment, depth + 1) is not string part)
            {
                return null;
            }

            return function == TextMethods.Contains ? AgniText.Contains(text, part)
                : function == TextMethods.StartsWith ? AgniText.StartsWith(text, part)
                : AgniText.EndsWith(text, part);
        }

        if (arguments.Length != 0)
        {
            return null;
        }

        return (function, target) switch
        {
            (_, long whole) when function == BuiltIns.ToFloat => (double)whole,
            (_, long whole) when function == BuiltIns.ToInt => whole,
            (_, double real) when function == BuiltIns.IsNaN => double.IsNaN(real),
            (_, double real) when function == BuiltIns.IsFinite => double.IsFinite(real),
            _ => null,
        };
    }
}
