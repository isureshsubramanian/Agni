using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed record FormatResult(string Text, string? Reason)
{
    public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];

    public bool IsFormatted => Reason is null;
}

public static class Formatter
{
    public static string Format(SyntaxTree tree) => FormatWithReason(tree).Text;

    public static FormatResult FormatWithReason(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        string source = tree.File.Text;
        string? problem = FindProblem(tree);
        if (problem is not null)
        {
            return new FormatResult(source, problem) { Diagnostics = tree.Diagnostics };
        }

        List<FormatItem> items = FormatPlanner.Plan(tree);
        string formatted = FormatLayout.Run(source, items);
        if (!FormatCheck.SameTokens(source, formatted))
        {
            return new FormatResult(source, "The formatter could not lay this file out without changing its tokens, so the file was left as it is.");
        }

        return new FormatResult(formatted, null);
    }

    public static FormatResult FormatText(string text, string path = "input.agni")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);
        return FormatWithReason(Parser.Parse(new SourceFile(path, text)));
    }

    public static string OneLine(SyntaxTree tree, SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(node);
        string text = tree.File.Text;
        List<FormatItem> items = FormatPlanner.Plan(text, node);
        var line = new StringBuilder();
        FormatItem? previous = null;
        for (int i = 0; i < items.Count; i++)
        {
            FormatItem item = items[i];
            if (item.Has(ItemFlags.DropComma) || IsTrailingComma(items, i))
            {
                continue;
            }

            if (previous is not null && !FormatLayout.NoSpaceBetween(previous, item))
            {
                line.Append(' ');
            }

            line.Append(item.IsVerbatim ? OneSpaced(text.AsSpan(item.Start, item.End - item.Start)) : text.Substring(item.Start, item.End - item.Start));
            previous = item;
        }

        return line.ToString();
    }

    public static string? MultilinePromiseText(SyntaxTree tree, PromiseSyntax promise)
    {
        ArgumentNullException.ThrowIfNull(tree);
        string[] lines = tree.TextOf(promise.Condition!).ReplaceLineEndings("\n").Split('\n');
        if (lines.Length == 1)
        {
            return null;
        }

        int indent = tree.File.GetPosition(promise.Keyword.Span.Start).Column - 1;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int leading = line.Length - line.TrimStart().Length;
            lines[i] = line[Math.Min(leading, indent)..].TrimEnd();
        }

        return tree.TextOf(promise.Keyword) + " " + string.Join("\n", lines);
    }

    private static bool IsTrailingComma(List<FormatItem> items, int index) =>
        items[index] is { IsVerbatim: false, Kind: TokenKind.Comma }
        && index + 1 < items.Count
        && items[index + 1] is { IsVerbatim: false, Kind: TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace };

    private static string OneSpaced(ReadOnlySpan<char> text)
    {
        var line = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = line.Length > 0;
                continue;
            }

            if (space)
            {
                line.Append(' ');
                space = false;
            }

            line.Append(c);
        }

        return line.ToString();
    }

    private static string? FindProblem(SyntaxTree tree)
    {
        List<Diagnostic> errors = [.. tree.Diagnostics.Where(d => d.Severity == Severity.Error && d.Code != DiagnosticCodes.NotYetSupported.Code)];
        if (errors.Count == 0)
        {
            return HasSkippedOrMissingTokens(tree.Root)
                ? "The file has text the parser had to skip or fill in, so it was left as it is: formatting it could move text that is being fixed."
                : null;
        }

        Diagnostic first = errors[0];
        string count = errors.Count == 1 ? "1 syntax error" : $"{errors.Count} syntax errors";
        return $"The file has {count} (first: {first.Code} at line {first.Location.Start.Line}: {first.Message}), so it was left as it is: formatting broken code could move text that is being fixed.";
    }

    private static bool HasSkippedOrMissingTokens(SyntaxNode root) =>
        root.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.SkippedTokens)
        || root.DescendantTokens().Any(t => t.IsMissing);
}
