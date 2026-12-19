using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SavedTestBodies
{
    public static async Task<HashSet<string>> OfAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests)
        {
            SyntaxNode block = test.Body;
            if (block.Kind == SyntaxKind.Block)
            {
                bodies.Add(tree.TextOf(block).ReplaceLineEndings("\n"));
            }
        }

        return bodies;
    }

    public static string Block(string body) => "{\n" + body + "}";

    public static string Written(string sourceText, string original, string text) =>
        GeneratedTestCommand.UsesWindowsLineEndings(sourceText)
            ? text.ReplaceLineEndings("\r\n")
            : sourceText.TrimEnd(' ', '\t', '\r', '\n') + text[original.TrimEnd(' ', '\t', '\r', '\n').Length..];
}
