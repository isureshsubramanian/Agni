using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record CheckedRoute(
    FunctionSymbol Function,
    SyntaxNode Declaration,
    string Method,
    IReadOnlyList<WebPiece> Pieces,
    IReadOnlyList<RouteQuery> Query,
    IReadOnlyList<RouteInput> Inputs,
    IReadOnlyList<RouteAccessTerm> Access,
    bool NeedsFresh,
    bool NeedsDevice,
    WebLimits Limits,
    TextSpan Span)
{
    public string Shape => Method + " " + (Pieces.Count == 0 ? "/" : string.Concat(Pieces.Select(static piece => piece.IsValue ? "/{}" : "/" + piece.Text)));
}
