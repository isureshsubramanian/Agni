using Agni.Diagnostics;

namespace Agni.Core;

public enum CorePromiseKind
{
    Requires,

    Ensures,
}

public sealed record CorePromise(CorePromiseKind Kind, string Helper, string Text, TextSpan Span)
{
    public IReadOnlyList<string> EntryValues { get; init; } = [];
}
