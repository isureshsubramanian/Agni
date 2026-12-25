using Agni.Diagnostics;

namespace Agni.Semantics;

public sealed record ServeCall(bool GivesDatabase, AgniType? Settings, TextSpan Span);
