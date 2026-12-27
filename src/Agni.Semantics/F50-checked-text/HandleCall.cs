using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record HandleCall(HandleLibrary Library, HandleFunction? Function, SyntaxNode? Handle, IReadOnlyList<SyntaxNode> Values)
{
    public bool IsOpening => Function is null;

    public SqlCommandText? Command { get; init; }

    public SyntaxNode? Most { get; init; }

    public AgniType? Row { get; init; }

    public IReadOnlyList<HandleField> Fields { get; init; } = [];
}

public sealed record CheckedTextUse(string Written, SqlUse Use, TextSpan Span, IReadOnlyList<string> Values, IReadOnlyList<HandleField>? Fields);
