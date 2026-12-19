using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed class SyntaxTree
{
    public SyntaxTree(SourceFile file, SyntaxNode root, IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(diagnostics);
        File = file;
        Root = root;
        Diagnostics = [.. diagnostics];
    }

    public SourceFile File { get; }

    public SyntaxNode Root { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public SyntaxCursor RootCursor => SyntaxCursor.ForRoot(Root);

    public string TextOf(SyntaxElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return File.Text.Substring(element.Span.Start, element.Span.Length);
    }

    public string Rebuild() => Rebuild(Root);

    public string Rebuild(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var text = new StringBuilder(node.FullSpan.Length);
        foreach (SyntaxToken token in node.DescendantTokens())
        {
            if (!token.IsSynthetic && !token.IsMissing)
            {
                text.Append(File.Text, token.FullSpan.Start, token.FullSpan.Length);
            }
        }

        return text.ToString();
    }

    public string Dump() => Dump(Root);

    public string Dump(SyntaxElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var text = new StringBuilder();
        var pending = new Stack<(SyntaxElement? Element, bool Close)>();
        pending.Push((element, false));
        while (pending.Count > 0)
        {
            (SyntaxElement? current, bool close) = pending.Pop();
            if (close)
            {
                text.Append(')');
                continue;
            }

            if (text.Length > 0 && text[^1] != '(')
            {
                text.Append(' ');
            }

            if (current is SyntaxToken token)
            {
                text.Append(Describe(token));
                continue;
            }

            var node = (SyntaxNode)current!;
            text.Append('(').Append(node.Kind);
            pending.Push((null, true));
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                pending.Push((node.Children[i], false));
            }
        }

        return text.ToString();
    }

    private string Describe(SyntaxToken token)
    {
        if (token.IsMissing)
        {
            return "<missing " + token.Kind + ">";
        }

        if (token.Kind == TokenKind.NewLine)
        {
            return "<newline>";
        }

        if (token.Kind == TokenKind.EndOfFile)
        {
            return "<end>";
        }

        return TextOf(token);
    }
}
