using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreDatabaseAction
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

public enum CoreDatabasePart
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

public sealed record CoreDatabaseCall(CoreDatabaseAction Action, SqlCommandText? Command, CoreExpression? Database, CoreExpression? Values, CoreExpression? Most, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public IReadOnlyList<DatabaseField> Fields { get; init; } = [];

    public string? Package { get; init; }

    public string? Function { get; init; }

    public IReadOnlyList<CoreExpression> Parts => [.. new[] { Database, Values, Most }.OfType<CoreExpression>()];
}

public sealed record CoreDatabaseValue(CoreDatabasePart Part, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span);
