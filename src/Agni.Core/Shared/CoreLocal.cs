using Agni.Diagnostics;

namespace Agni.Core;

public enum CoreLocalKind
{
    Parameter,

    Let,

    Var,

    LoopValue,

    Temporary,
}

public sealed record CoreLocal(int Index, string Name, CoreType Type, CoreLocalKind Kind, TextSpan Span)
{
    public bool IsChangeable => Kind is CoreLocalKind.Var or CoreLocalKind.Temporary;

    public override string ToString() => Name;
}
