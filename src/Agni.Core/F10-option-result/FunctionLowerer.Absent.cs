using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreType _returnType = CoreType.Nothing;

    private CoreGetField? LowerTry(SyntaxNode expression, List<CoreStatement> into)
    {
        SyntaxNode operand = Expression(expression);
        AgniType type = _file.TypeOf(operand);
        bool absent = type.Kind == TypeKind.Option;
        TextSpan mark = expression.LastToken.Span;
        CoreRead held = Hold(LowerValue(operand, into), operand.Span, into);
        CoreExpression passed = absent
            ? new CoreConstruct(_returnType, BuiltInTypes.None, [], mark)
            : new CoreConstruct(
                _returnType,
                BuiltInTypes.Err,
                [new CoreGetField(held, BuiltInTypes.Err, 0, CoreLowering.TypeOf(type.Failure!), mark)],
                mark);
        into.Add(new CoreIf(
            new CoreIsCase(held, absent ? BuiltInTypes.None : BuiltInTypes.Err, mark),
            [new CoreJump(CoreJumpKind.Return, null, passed, mark)],
            [],
            mark));
        AgniType kept = type.Element!;
        return kept.Kind == TypeKind.Nothing
            ? null
            : new CoreGetField(held, absent ? BuiltInTypes.Some : BuiltInTypes.Ok, 0, CoreLowering.TypeOf(kept), expression.Span);
    }

    private CoreGetField LowerUnwrap(SyntaxNode call, FieldAccessSyntax access, List<CoreStatement> into)
    {
        CoreRead held = Hold(LowerValue(access.Target, into), access.Target.Span, into);
        TextSpan at = access.Name.Span;
        into.Add(new CoreCheck(CoreCheckKind.Present, new CoreIsCase(held, BuiltInTypes.Some, at), TextOf(call), at));
        return new CoreGetField(held, BuiltInTypes.Some, 0, TypeOf(call), call.Span);
    }

    private CoreExpression LowerUnwrapResult(SyntaxNode call, FieldAccessSyntax access, List<CoreStatement> into)
    {
        AgniType type = _file.TypeOf(access.Target);
        CoreRead held = Hold(LowerValue(access.Target, into), access.Target.Span, into);
        TextSpan at = access.Name.Span;
        var failure = new CoreGetField(held, BuiltInTypes.Err, 0, CoreLowering.TypeOf(type.Failure!), at);
        into.Add(new CoreIf(
            new CoreIsCase(held, BuiltInTypes.Ok, at),
            [],
            [new CoreCheck(CoreCheckKind.Failed, AsText(failure, at), string.Empty, at)],
            at));
        return type.Element!.Kind == TypeKind.Nothing
            ? CallAlreadyDone
            : new CoreGetField(held, BuiltInTypes.Ok, 0, TypeOf(call), call.Span);
    }

    private CoreRead Hold(CoreExpression value, TextSpan span, List<CoreStatement> into)
    {
        if (value is CoreRead { Local.IsChangeable: false } stable)
        {
            return stable;
        }

        CoreLocal held = Temporary(value.Type, span);
        into.Add(Set(held, value, span));
        return new CoreRead(held, span);
    }

    private bool LowerTryEffect(SyntaxNode inner, List<CoreStatement> into)
    {
        if (inner.Kind != SyntaxKind.TryExpression || _file.TypeOf(inner).Kind != TypeKind.Nothing)
        {
            return false;
        }

        _ = LowerTry(inner, into);
        return true;
    }
}
