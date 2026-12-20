using Agni.Diagnostics;

namespace Agni.Core;

public abstract record CoreExpression(CoreType Type, TextSpan Span);

public sealed record CoreConstant(CoreType Type, object Value, TextSpan Span) : CoreExpression(Type, Span);

public sealed record CoreRead(CoreLocal Local, TextSpan Span) : CoreExpression(Local.Type, Span);

public sealed record CorePrimitive(CoreOperation Operation, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public CoreResultCheck? ResultCheck { get; init; }

    public bool Written { get; init; }

    public bool IsLoopIncrement { get; init; }
}

public sealed record CoreResultCheck(CoreLocal Value, IReadOnlyList<CoreStatement> Checks);

public sealed record CoreCall(string Function, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public IReadOnlyList<CoreType> TypeArguments { get; init; } = [];
}

public sealed record CoreInterfaceCall(CoreExpression Target, string Interface, string Member, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span);

public sealed record CoreChoose(CoreExpression Condition, CoreExpression WhenTrue, CoreExpression WhenFalse, TextSpan Span)
    : CoreExpression(WhenTrue.Type, Span);
