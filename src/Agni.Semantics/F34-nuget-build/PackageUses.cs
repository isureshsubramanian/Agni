using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record PackageUse(string? Name, SourceLocation Location);

public static class PackageUses
{
    private const int LongestName = 100;

    public static IReadOnlyList<PackageUse> Collect(CheckedProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var uses = new List<PackageUse>();
        foreach (CheckedFile file in program.Files.Values.OrderBy(static f => f.Tree.File.Path, StringComparer.Ordinal))
        {
            uses.AddRange(Collect(file.Tree));
        }

        return uses;
    }

    public static IReadOnlyList<PackageUse> Collect(SyntaxTree tree) =>
        [.. CollectWritten(tree).Where(static use => use.Name is null || (use.Name != HandleLibrary.DatabasePackage && !DatabaseInterop.IsDatabaseLibrary(use.Name) && !TextLibraries.IsTrusted(use.Name)))];

    public static IReadOnlyList<PackageUse> CollectWritten(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var uses = new List<PackageUse>();
        foreach (SyntaxNode line in tree.Root.ChildNodes().Where(static n => n.Kind == SyntaxKind.UseLine && n.ChildNodes().Any(static c => c.Kind != SyntaxKind.SkippedTokens)))
        {
            SyntaxNode text = line.ChildNodes().First();
            var location = new SourceLocation(tree.File, text.Span);
            SyntaxToken[] tokens = [.. text.DescendantTokens()];
            if (tokens is [{ Kind: TokenKind.TextLiteral, IsMissing: false } literal])
            {
                string raw = tree.TextOf(literal);
                string name = raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"' ? raw[1..^1] : string.Empty;
                uses.Add(new PackageUse(IsPackageName(name) ? name : null, location));
            }
            else
            {
                uses.Add(new PackageUse(null, location));
            }
        }

        return uses;
    }

    public static bool IsPackageName(string? name) =>
        name is { Length: > 0 and <= LongestName }
        && (char.IsAsciiLetterOrDigit(name[0]) || name[0] == '_')
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    public static void Attach(CheckedProgram program, IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (CheckedFile file in program.Files.Values)
        {
            Diagnostic[] own = [.. diagnostics.Where(d => ReferenceEquals(d.Location.File, file.Tree.File))];
            if (own.Length > 0)
            {
                file.Diagnostics = [.. file.Diagnostics, .. own];
            }
        }
    }
}
