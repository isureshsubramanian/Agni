using Agni.Diagnostics;

namespace Agni.Core;

public sealed record CoreFunctionValue(string Function, CoreExpression? Captures, CoreType Type, TextSpan Span) : CoreExpression(Type, Span)
{
    public IReadOnlyList<CoreType> TypeArguments { get; init; } = [];
}
