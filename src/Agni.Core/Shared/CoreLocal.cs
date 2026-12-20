using Agni.Diagnostics;

namespace Agni.Core;

public enum CoreLocalKind
{
    Parameter,

    Let,

    Var,

    LoopValue,

    Temporary,

    OwnedParameter,

    MutParameter,
}

public sealed record CoreLocal(int Index, string Name, CoreType Type, CoreLocalKind Kind, TextSpan Span)
{
    public string? RangeType { get; init; }

    public CoreRangeShape? RangeShape { get; init; }

    public string? WrittenType { get; init; }

    public bool IsChangeable => Kind is CoreLocalKind.Var or CoreLocalKind.Temporary or CoreLocalKind.OwnedParameter or CoreLocalKind.MutParameter;

    public override string ToString() => Name;
}
