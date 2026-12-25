using Agni.Syntax;

namespace Agni.Semantics;

public sealed record FileCallUse(FunctionSymbol Function, SyntaxNode Value, IReadOnlyList<string> Kinds);
