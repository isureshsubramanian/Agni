using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record CheckedStaticLine(SyntaxNode Node, string Folder, string Address, IReadOnlyList<RouteAccessTerm> Access, TextSpan Span)
{
    public bool IsPublic => Access.Any(static term => term.Kind == Agni.Runtime.WebAccessKind.Public);

    public string Written(string text) => text.Substring(Span.Start, Span.Length);
}
