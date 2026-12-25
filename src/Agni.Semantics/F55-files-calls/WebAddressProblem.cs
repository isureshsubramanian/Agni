using Agni.Syntax;

namespace Agni.Semantics;

public sealed record WebAddressProblem(string Message, SyntaxNode? Value);
