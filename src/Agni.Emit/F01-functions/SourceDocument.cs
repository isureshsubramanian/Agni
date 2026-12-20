using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Agni.Emit;

public static class AgniLanguage
{
    public static readonly Guid Id = new("47eafd58-e931-4471-939b-e1680efdd133");

    public static readonly Guid Sha256HashAlgorithm = new("8829d00f-11b8-4213-878b-770e8597ac16");

    public static readonly Guid EmbeddedSource = new("0e8a571b-6926-466e-b4ad-8ab04611f5fe");
}

public sealed class SourceDocument
{
    internal SourceDocument(ProgramWriter program, int row, string name, string? sourceText)
    {
        Program = program;
        Row = row;
        Name = name;
        Content = sourceText is null ? [] : [.. Encoding.UTF8.GetBytes(sourceText)];
        ContentHash = sourceText is null ? [] : [.. SHA256.HashData(Content.AsSpan())];
    }

    public ImmutableArray<byte> Content { get; }

    public string Name { get; }

    public ImmutableArray<byte> ContentHash { get; }

    internal ProgramWriter Program { get; }

    internal int Row { get; }

    public override string ToString() => Name;
}

public readonly record struct SourceSpan
{
    public const int MaxLine = 0x1FFFFFFF;

    public const int MaxColumn = 0xFFFF;

    public SourceSpan(int startLine, int startColumn, int endLine, int endColumn)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(startLine, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startLine, MaxLine);
        ArgumentOutOfRangeException.ThrowIfLessThan(endLine, startLine);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endLine, MaxLine);
        ArgumentOutOfRangeException.ThrowIfLessThan(startColumn, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startColumn, MaxColumn);
        ArgumentOutOfRangeException.ThrowIfLessThan(endColumn, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endColumn, MaxColumn);
        if (endLine == startLine && endColumn <= startColumn)
        {
            throw new ArgumentOutOfRangeException(nameof(endColumn), endColumn, "On one line the end column must come after the start column.");
        }

        StartLine = startLine;
        StartColumn = startColumn;
        EndLine = endLine;
        EndColumn = endColumn;
    }

    public int StartLine { get; }

    public int StartColumn { get; }

    public int EndLine { get; }

    public int EndColumn { get; }
}
