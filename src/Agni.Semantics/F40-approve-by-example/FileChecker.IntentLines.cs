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
                case SyntaxKind.InterfaceDeclaration when !_broken.Contains(item)
                    && _symbols.TryGetValue(item, out Symbol? symbol) && symbol is InterfaceSymbol { IsPublic: true } iface:
                    foreach (FunctionSymbol member in iface.Members)
                    {
                        SyntaxNode declaration = member.Declaration!;
                        if (TreeReader.NameToken(declaration) is { } memberName)
                        {
                            CheckIntentLine(declaration, memberName, iface.Name, "interface member");
                        }
                    }

                    break;
                case SyntaxKind.KeeperDeclaration:
                    string? keeper = item.ChildTokens().FirstOrDefault(t => t.Kind == TokenKind.TypeName) is { } keeperName ? TextOf(keeperName) : null;
                    foreach (SyntaxNode member in item.ChildNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration))
                    {
                        CheckIntentLine(member, keeper);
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
        if (function.IsPublic || RouteLineSyntax.Of(node) is not null || AccountMessageLineSyntax.Of(node) is not null)
        {
            CheckIntentLine(node, function.Name, owner, "function");
        }
    }

    private void CheckIntentLine(SyntaxNode node, SyntaxToken token, string? owner, string declaration)
    {
        if (token.IsMissing || _broken.Contains(node))
        {
            return;
        }

        int line = _file.GetLine(node.Span.Start);
        int lineStart = _file.GetLineSpan(line).Start;
        bool canHaveIntent = node.Kind != SyntaxKind.InterfaceMember
            || _file.Text.AsSpan(lineStart, node.Span.Start - lineStart).IsWhiteSpace();
        string above = canHaveIntent && line > 1 ? _file.GetLineText(line - 1).Trim() : string.Empty;
        if (above.StartsWith(CommentStart, StringComparison.Ordinal) && above[CommentStart.Length..].Trim().Length > 0)
        {
            return;
        }

        string name = owner is null ? TextOf(token) : owner + "." + TextOf(token);
        string why = above.StartsWith(CommentStart, StringComparison.Ordinal) ? "the comment directly above it is empty"
            : canHaveIntent && above.Length == 0 && line > 2 && IsComment(line - 2) ? "a blank line separates it from the comment above"
            : "there is no comment directly above it";
        Report(
            DiagnosticCodes.IntentLineMissing,
            token.Span,
            $"The public {declaration} {name} has no intent line: {why}. Write one plain sentence on the line directly above it, as a comment starting with {CommentStart}, saying what {name} is for.");
    }
}
