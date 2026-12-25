using Agni.Semantics;

namespace Agni.Core;

public sealed record CoreRouteAnswer(RouteAnswerKind Kind, CoreType Type)
{
    public string? Writer { get; init; }

    public string? At { get; init; }

    public CoreRouteAnswer? Ok { get; init; }

    public string? Unwrap { get; init; }

    public string? Status { get; init; }

    public string? Title { get; init; }

    public string? Case { get; init; }

    public string? Detail { get; init; }
}
