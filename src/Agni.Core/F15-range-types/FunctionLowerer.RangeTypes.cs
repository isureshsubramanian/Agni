using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreExpression Compute(SyntaxNode expression, List<CoreStatement> into)
    {
        CoreExpression value = _file.RangeConversions.TryGetValue(expression, out RangeTypeSymbol? conversion)
            ? LowerRangeConversion(expression, conversion, into)
            : ComputePlain(expression, into);
        return CheckedRange(expression, value, into);
    }

    private CoreExpression CheckedRange(SyntaxNode node, CoreExpression value, List<CoreStatement> into)
    {
        if (!_file.RangeChecks.TryGetValue(node, out RangeTypeSymbol? range))
        {
            return value;
        }

        CoreExpression kept = value is CoreConstant ? value : Hold(value, node.Span, into);
        into.Add(new CoreCheck(CoreCheckKind.RangeRule, new CoreCall(range.Helper, [kept], CoreType.Bool, node.Span), range.RuleText, node.Span)
        {
            Promiser = range.Name,
        });
        return kept;
    }

    private CoreChoose LowerRangeConversion(SyntaxNode call, RangeTypeSymbol range, List<CoreStatement> into)
    {
        SyntaxNode argument = Expression(call.ChildNode(SyntaxKind.ArgumentList)!.ChildNodes().First(n => n.Kind == SyntaxKind.Argument));
        CoreExpression value = LowerValue(argument, into);
        CoreExpression kept = value is CoreConstant ? value : Hold(value, argument.Span, into);
        CoreType result = TypeOf(call);
        return new CoreChoose(
            new CoreCall(range.Helper, [kept], CoreType.Bool, call.Span),
            new CoreConstruct(result, BuiltInTypes.Ok, [kept], call.Span),
            new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstant(CoreType.Text, range.FailureText, call.Span)], call.Span),
            call.Span);
    }

    public CoreFunction LowerRuleHelper(RangeTypeSymbol range)
    {
        CoreLocal value = Declare(range.Value, CoreLocalKind.Parameter);
        _returnType = CoreType.Bool;
        var body = new List<CoreStatement>();
        CoreExpression kept = LowerValue(range.Rule, body);
        body.Add(new CoreJump(CoreJumpKind.Return, null, kept, range.Rule.Span));
        return new CoreFunction(
            range.Helper,
            CoreFunctionKind.Function,
            IsPublic: false,
            [value],
            CoreType.Bool,
            [.. _locals],
            body,
            range.Declaration!.Span,
            range.NameSpan);
    }

    internal static CoreRangeType DescribeRange(RangeTypeSymbol range) =>
        new(range.Name, CoreLowering.TypeOf(range.Base), range.Helper, range.RuleText, range.IsPublic, range.Declaration!.Span);
}
