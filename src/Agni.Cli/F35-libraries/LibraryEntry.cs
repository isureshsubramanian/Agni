using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class LibraryEntry
{
    public static IEnumerable<string> UsedFiles(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Root.ChildNodes()
            .Where(static n => (n.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine) && !n.ChildNodes().Any())
            .Select(n => tree.TextOf(n.ChildTokens().Last(t => t.Kind != TokenKind.NewLine)) + ".agni");
    }

    public static async Task<(string? Entry, string? Problem)> FindInFolderAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string[] files = Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*.agni")
                .Where(static path => path.EndsWith(".agni", SingleFileCommands.ExtensionComparison) && !ProofCode.IsProofFile(path))
                .Order(StringComparer.Ordinal)]
            : [];
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string text;
            try
            {
                text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return (null, $"The file '{ShownPaths.Slashes(file)}' could not be read: {exception.Message}");
            }

            used.UnionWith(UsedFiles(Parser.Parse(new SourceFile(file, text))));
        }

        string[] entries = [.. files.Where(path => !used.Contains(Path.GetFileName(path)))];
        return entries.Length switch
        {
            1 => (entries[0], null),
            0 when files.Length == 0 => (null, $"There is no .agni file in {folder}, so there is no library to build."),
            0 => (null, $"Every .agni file in {folder} is named by another file's use line, so there is no entry file to build the library from. The entry file is the one .agni file that no other file uses."),
            _ => (null, $"dotnet build builds a library from its entry file, the one .agni file in {folder} that no other file uses, but there are {entries.Length}: "
                + string.Join(", ", entries.Select(Path.GetFileName)) + ". Add use lines to one of them so that it uses the others, or move the extra files out of the folder."),
        };
    }
}
