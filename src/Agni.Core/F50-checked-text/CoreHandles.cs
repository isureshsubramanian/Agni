using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreHandleAction
{
    Open,

    Ask,

    Begin,

    Save,

    Undo,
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

    Choose,

    Fail,
}

public sealed record CoreHandleCall(CoreHandleAction Action, CheckedCommand? Command, CoreExpression? Database, CoreExpression? Values, CoreExpression? Most, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public IReadOnlyList<HandleField> Fields { get; init; } = [];

    public string? Package { get; init; }

    public string? Function { get; init; }

    public bool UsesOpeningSettings { get; init; }

    public IReadOnlyList<string> OpeningSettingNames { get; init; } = [];

    public bool GivesRows { get; init; }

    public IReadOnlyList<CoreExpression> Parts => [.. new[] { Database, Values, Most }.OfType<CoreExpression>()];
}

public sealed record CoreHandleValue(CoreHandlePart Part, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span)
{
    public string? Function { get; init; }
}
