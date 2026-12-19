using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed record FormatResult(string Text, string? Reason)
{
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
            return new FormatResult(source, problem);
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
