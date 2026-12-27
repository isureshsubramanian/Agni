using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreHandleAction
{
    Open,

    Read,

    Change,

    ChangeRead,

    ChangeMany,

    Begin,

    Save,

    Undo,

    Named,
}

public enum CoreHandlePart
{
    NewValues,

    AddValue,

    AddList,

    EndRow,

    Failed,

    FailureKind,

    FailureMessage,

    Opened,

    Changed,

    Count,

    IsNone,

    Value,

    ForUser,

    WithLimit,

    Fail,
}

public sealed record CoreHandleCall(CoreHandleAction Action, SqlCommandText? Command, CoreExpression? Database, CoreExpression? Values, CoreExpression? Most, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public IReadOnlyList<HandleField> Fields { get; init; } = [];

    public string? Package { get; init; }

    public string? Function { get; init; }

    public IReadOnlyList<CoreExpression> Parts => [.. new[] { Database, Values, Most }.OfType<CoreExpression>()];
}

public sealed record CoreHandleValue(CoreHandlePart Part, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span);
