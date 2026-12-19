using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{

    private void CheckIntentLines()
    {
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration:
                    CheckIntentLine(item, null);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration:
                    string? owner = item.ChildTokens().FirstOrDefault(t => t.Kind == TokenKind.TypeName) is { } typeName ? TextOf(typeName) : null;
                    foreach (SyntaxNode member in item.ChildNodes().SelectMany(n => n.ChildNodes()).Where(n => n.Kind == SyntaxKind.FunctionDeclaration))
                    {
                        CheckIntentLine(member, owner);
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private bool IsComment(int line) => _file.GetLineText(line).Trim().StartsWith(CommentStart, StringComparison.Ordinal);

    private void CheckIntentLine(SyntaxNode node, string? owner)
    {
        var function = new FunctionSyntax(node);
        if (!function.IsPublic || function.Name.IsMissing || _broken.Contains(node))
        {
            return;
        }

        int line = _file.GetLine(node.Span.Start);
        string above = line > 1 ? _file.GetLineText(line - 1).Trim() : string.Empty;
        if (above.StartsWith(CommentStart, StringComparison.Ordinal) && above[CommentStart.Length..].Trim().Length > 0)
        {
            return;
        }

        string name = owner is null ? TextOf(function.Name) : owner + "." + TextOf(function.Name);
        string why = above.StartsWith(CommentStart, StringComparison.Ordinal) ? "the comment directly above it is empty"
            : above.Length == 0 && line > 2 && IsComment(line - 2) ? "a blank line separates it from the comment above"
            : "there is no comment directly above it";
        Report(
            DiagnosticCodes.IntentLineMissing,
            function.Name.Span,
            $"The public function {name} has no intent line: {why}. Write one plain sentence on the line directly above it, as a comment starting with {CommentStart}, saying what {name} is for.");
    }
}
