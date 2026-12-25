using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record LinkUse(FunctionSymbol Route, IReadOnlyList<WebPiece> Pieces, IReadOnlyList<LinkQuery> Query, IReadOnlyDictionary<string, SyntaxNode> Values);
