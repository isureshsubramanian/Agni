using Agni.Diagnostics;
using Agni.Runtime;

namespace Agni.Semantics;

public sealed record RouteAccessTerm(WebAccessKind Kind, CaseSymbol? Case, TextSpan Span);
