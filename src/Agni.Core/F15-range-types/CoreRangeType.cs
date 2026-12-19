using Agni.Diagnostics;

namespace Agni.Core;

public sealed record CoreRangeType(string Name, CoreType Base, string Helper, string Rule, bool IsPublic, TextSpan Span, string? Parent = null);
