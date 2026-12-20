using Agni.Diagnostics;

namespace Agni.Core;

public sealed record CoreRef(CoreLocal Local, TextSpan Span) : CoreExpression(Local.Type, Span);
