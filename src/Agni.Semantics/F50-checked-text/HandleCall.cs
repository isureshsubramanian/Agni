using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record HandleCall(HandleLibrary Library, HandleFunction? Function, SyntaxNode? Handle, IReadOnlyList<SyntaxNode> Values)
{
    public string RuntimePackage => OpeningPackage ?? (Library.IsLegacy ? HandleLibrary.DatabasePackage : Library.Package);

    public bool IsOpening => Function is null;

    public string? OpeningPackage { get; init; }

    public HandleSetting? OpeningSetting { get; init; }

    public IReadOnlyList<string> OpeningSettingNames { get; init; } = [];

    public CheckedCommand? Command { get; init; }

    public SyntaxNode? Most { get; init; }

    public AgniType? Row { get; init; }

    public IReadOnlyList<HandleField> Fields { get; init; } = [];
}
