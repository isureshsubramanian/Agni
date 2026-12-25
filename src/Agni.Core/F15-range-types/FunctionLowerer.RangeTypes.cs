using Agni.Diagnostics;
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

        _file.RangeCheckedAbove.TryGetValue(node, out RangeTypeSymbol? known);
        RangeTypeSymbol[] pending = [.. range.Chain.Where(r => known is null || !known.Descends(r))];
        CoreExpression kept = value is CoreConstant ? value : Hold(value, node.Span, into);
        foreach (RangeTypeSymbol step in pending)
        {
            into.Add(new CoreCheck(CoreCheckKind.RangeRule, new CoreCall(Names.Rule(step), [kept], CoreType.Bool, node.Span), step.RuleText, node.Span)
            {
                Promiser = step.Name,
                IsRangeFit = true,
            });
        }

        return kept;
    }

    private CoreChoose LowerRangeConversion(SyntaxNode call, RangeTypeSymbol range, List<CoreStatement> into)
    {
        SyntaxNode argument = Expression(call.ChildNode(SyntaxKind.ArgumentList)!.ChildNodes().First(n => n.Kind == SyntaxKind.Argument));
        CoreExpression value = LowerValue(argument, into);
        CoreExpression kept = value is CoreConstant ? value : Hold(value, argument.Span, into);
        CoreType result = TypeOf(call);
        CoreChoose answer = new(
            new CoreCall(Names.Rule(range), [kept], CoreType.Bool, call.Span),
            new CoreConstruct(result, BuiltInTypes.Ok, [kept], call.Span),
            new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstant(CoreType.Text, range.FailureText, call.Span)], call.Span),
            call.Span);
        for (RangeTypeSymbol? parent = range.Parent; parent is not null; parent = parent.Parent)
        {
            answer = new CoreChoose(
                new CoreCall(Names.Rule(parent), [kept], CoreType.Bool, call.Span),
                answer,
                new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstant(CoreType.Text, parent.FailureText, call.Span)], call.Span),
                call.Span);
        }

        return answer;
    }

    private List<CoreStatement> EntryFor(IReadOnlyList<(AgniType Type, CoreLocal Local, TextSpan Span)> received)
    {
        var checks = new List<CoreStatement>();
        foreach ((AgniType type, CoreLocal local, TextSpan span) in received)
        {
            if (WebValueLowering.Checked(type) is { } checkedType)
            {
                checks.Add(WebValueLowering.EntryCheck(checkedType, local, span));
            }
            else if (type.Kind == TypeKind.Range && type.Range is { } range)
            {
                foreach (RangeTypeSymbol step in range.Chain)
                {
                    checks.Add(new CoreCheck(CoreCheckKind.RangeRule, new CoreCall(Names.Rule(step), [new CoreRead(local, span)], CoreType.Bool, span), step.RuleText, span)
                    {
                        Promiser = step.Name,
                    });
                }
            }
            else if (EntryChecks.HoldsRange(type))
            {
                bool isReceiver = ReferenceEquals(local, _receiver);
                string parameter = isReceiver && type.Data is { Name: var record }
                    ? char.ToLowerInvariant(record[0]) + record[1..]
                    : local.Name;
                CoreLocal held = Temporary(CoreType.Text, span);
                checks.Add(new CoreSet(held, new CoreCall(_lifted.Entry.HelperFor(type), [new CoreRead(local, span)], CoreType.Text, span) { TypeArguments = CoreLowering.ParametersIn(local.Type) }, span));
                foreach (RangeTypeSymbol step in EntryChecks.RangesIn(type))
                {
                    CoreExpression? path = _lifted.Entry.FieldPathHelper(type, step, isReceiver) is { } helper
                        ? new CoreCall(helper, [new CoreRead(local, span)], CoreType.Text, span) { TypeArguments = CoreLowering.ParametersIn(local.Type) }
                        : null;
                    checks.Add(new CoreCheck(
                        CoreCheckKind.RangeRule,
                        new CorePrimitive(CoreOperation.NotEqual, [new CoreRead(held, span), new CoreConstant(CoreType.Text, Names.Qualify(step, step.Name), span)], CoreType.Bool, span),
                        step.RuleText,
                        span)
                    {
                        Promiser = step.Name,
                        RangeParameter = path is null ? string.Empty : parameter,
                        RangePath = path,
                    });
                }

                checks.AddRange(EntryChecks.CheckedTextsIn(type).Select(text => WebValueLowering.NestedCheck(text, held, span)));
            }
        }

        return checks;
    }

    public CoreFunction LowerRuleHelper(RangeTypeSymbol range)
    {
        CoreLocal value = Declare(range.Value, CoreLocalKind.Parameter);
        _returnType = CoreType.Bool;
        var body = new List<CoreStatement>();
        CoreExpression kept = LowerValue(range.Rule, body);
        body.Add(new CoreJump(CoreJumpKind.Return, null, kept, range.Rule.Span));
        return new CoreFunction(
            Names.Rule(range),
            CoreFunctionKind.Function,
            IsPublic: false,
            [value],
            CoreType.Bool,
            [.. _locals],
            body,
            range.Declaration!.Span,
            range.NameSpan);
    }

    internal static CoreRangeType DescribeRange(RangeTypeSymbol range, CoreNames names) =>
        new(names.Qualify(range, range.Name), names.TypeOf(range.Base), names.Rule(range), range.RuleText, range.IsPublic, range.Declaration!.Span, range.Parent is { } parent ? names.Qualify(parent, parent.Name) : null);
}
