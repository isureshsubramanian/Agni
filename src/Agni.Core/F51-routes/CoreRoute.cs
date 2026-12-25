using Agni.Diagnostics;
using Agni.Runtime;

namespace Agni.Core;

public sealed record CoreRoute(string Function, WebRoute Shape, IReadOnlyList<CoreType> ParameterTypes, TextSpan Span, bool IsWrittenPublic)
{
    public IReadOnlyList<string?> Readers { get; init; } = [];

    public CoreRouteAnswer? Answer { get; init; }
}
