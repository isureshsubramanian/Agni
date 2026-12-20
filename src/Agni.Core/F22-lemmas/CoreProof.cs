using Agni.Diagnostics;

namespace Agni.Core;

public enum CoreProofKind
{
    LemmaCall,

    Calc,

    Assert,

    Hole,
}

public sealed record CoreProofGoal(CoreExpression Condition, string Text, TextSpan Span);

public sealed record CoreProof(
    CoreProofKind Kind,
    IReadOnlyList<CoreStatement> Steps,
    IReadOnlyList<CoreProofGoal> Goals,
    CoreExpression? Conclusion,
    string Text,
    TextSpan Span) : CoreStatement(Span)
{
    public string? Lemma { get; init; }
}
