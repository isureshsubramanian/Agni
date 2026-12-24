using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CorePrimitive LowerTextIndex(SyntaxNode expression, SyntaxNode target, SyntaxNode position, List<CoreStatement> into)
    {
        TextSpan at = expression.ChildToken(TokenKind.OpenBracket)?.Span ?? expression.Span;
        var where = new CoreConstant(CoreType.Text, Formatter.OneLine(_file.Tree, expression), at);
        SyntaxNode range = Unwrap(position);
        if (range.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(range).Operator.Kind == TokenKind.DotDot)
        {
            var ends = new BinarySyntax(range);
            List<CoreExpression> values = Combine([LowerPart(target), LowerPart(ends.Left), LowerPart(ends.Right)], into);
            return new CorePrimitive(CoreOperation.TextPart, [.. values, where], CoreType.Text, at);
        }

        List<CoreExpression> operands = Combine([LowerPart(target), LowerPart(position)], into);
        return new CorePrimitive(CoreOperation.TextAt, [.. operands, where], CoreType.Text, at);
    }

    private CorePrimitive LowerTextCall(SyntaxNode call, FunctionSymbol function, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        var access = new FieldAccessSyntax(syntax.Callee);
        var parts = new List<Lowered> { LowerPart(access.Target) };
        parts.AddRange(syntax.Arguments.Select(a => LowerPart(a.Value)));
        List<CoreExpression> values = Combine(parts, into);
        if (TextFunctions.All.Contains(function))
        {
            return LowerTextFunction(call, function, values, access.Name.Span);
        }

        CoreOperation operation = function == TextMethods.Contains ? CoreOperation.TextContains
            : function == TextMethods.StartsWith ? CoreOperation.TextStartsWith
            : CoreOperation.TextEndsWith;
        return new CorePrimitive(operation, values, CoreType.Bool, access.Name.Span);
    }
}
