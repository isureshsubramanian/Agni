using Agni.Syntax;

namespace Agni.Semantics;

public sealed record WebCallUse(string Method, SyntaxNode Address, SyntaxNode? Body, AgniType? BodyType, SyntaxNode? Bearer, AgniType Answer);
