using Agni.Diagnostics;

namespace Agni.Core;

public enum CoreJumpKind
{
    Return,

    Break,

    Continue,
}

public enum CoreCheckKind
{
    Assert,

    Present,

    Failed,

    Requires,

    Ensures,

    RangeRule,

    Invariant,

    KeeperMade,

    KeeperVisitEnd,
}

public abstract record CoreStatement(TextSpan Span);

public sealed record CoreSet(CoreLocal Local, CoreExpression Value, TextSpan Span) : CoreStatement(Span)
{
    public bool NoShare { get; init; }
}

public sealed record CoreDo(CoreExpression Value, TextSpan Span) : CoreStatement(Span);

public sealed record CoreIf(
    CoreExpression Condition,
    IReadOnlyList<CoreStatement> Then,
    IReadOnlyList<CoreStatement> Else,
    TextSpan Span) : CoreStatement(Span);

public sealed record CoreLoop(
    int Id,
    IReadOnlyList<CoreStatement> Before,
    CoreExpression Condition,
    IReadOnlyList<CoreStatement> Body,
    IReadOnlyList<CoreStatement> Next,
    TextSpan Span) : CoreStatement(Span)
{
    public IReadOnlyList<CoreLoopPromise> Promises { get; init; } = [];

    public CoreLoopCounter? Counter { get; init; }

    public CoreParallelLoop? Parallel { get; init; }

    public CoreQuantifierLoop? Quantifier { get; init; }
}

public sealed record CoreParallelLoop(CoreLocal Source, CoreLocal Output, CoreLocal? Item, CoreFunctionValue? Task);

public sealed record CoreLoopPromise(bool IsInvariant, string Helper, IReadOnlyList<CoreExpression> Arguments, string Text, TextSpan Span);

public sealed record CoreLoopCounter(CoreLocal Counter, CoreLocal End);

public sealed record CoreQuantifierLoop(
    bool IsForall,
    CoreLocal Result,
    CoreLocal Item,
    CoreLocal? Items,
    CoreLocal Index,
    CoreLocal End,
    IReadOnlyList<CoreStatement> BodyPrelude,
    CoreExpression Body);

public sealed record CoreYield(CoreExpression Value, TextSpan Span) : CoreStatement(Span);

public sealed record CoreSequenceLoop(
    int Id,
    CoreExpression Source,
    CoreLocal? Item,
    IReadOnlyList<CoreStatement> Before,
    IReadOnlyList<CoreStatement> Body,
    TextSpan Span) : CoreStatement(Span)
{
    public IReadOnlyList<CoreLoopPromise> Promises { get; init; } = [];
}

public sealed record CoreJump(CoreJumpKind Kind, int? Loop, CoreExpression? Value, TextSpan Span) : CoreStatement(Span);

public sealed record CoreCheck(CoreCheckKind Kind, CoreExpression Condition, string Description, TextSpan Span) : CoreStatement(Span)
{
    public string Promiser { get; init; } = string.Empty;

    public string RangeParameter { get; init; } = string.Empty;

    public CoreExpression? RangePath { get; init; }

    public bool IsRangeFit { get; init; }

    public bool IsExitCode { get; init; }

    public bool IsUnwrap => Kind is CoreCheckKind.Present or CoreCheckKind.Failed;

    public string GivenBy { get; init; } = string.Empty;

    public bool Proved { get; init; }
}
