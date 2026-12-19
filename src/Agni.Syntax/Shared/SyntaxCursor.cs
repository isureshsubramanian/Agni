namespace Agni.Syntax;

public sealed class SyntaxCursor
{
    private SyntaxCursor(SyntaxNode node, SyntaxCursor? parent, int indexInParent)
    {
        Node = node;
        Parent = parent;
        IndexInParent = indexInParent;
    }

    public SyntaxNode Node { get; }

    public SyntaxCursor? Parent { get; }

    public int IndexInParent { get; }

    public SyntaxKind Kind => Node.Kind;

    public static SyntaxCursor ForRoot(SyntaxNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new SyntaxCursor(root, null, -1);
    }

    public IEnumerable<SyntaxCursor> ChildNodes()
    {
        for (int i = 0; i < Node.Children.Count; i++)
        {
            if (Node.Children[i] is SyntaxNode child)
            {
                yield return new SyntaxCursor(child, this, i);
            }
        }
    }

    public IEnumerable<SyntaxCursor> Ancestors()
    {
        for (SyntaxCursor? current = Parent; current is not null; current = current.Parent)
        {
            yield return current;
        }
    }

    public SyntaxCursor DeepestNodeAt(int offset)
    {
        SyntaxCursor current = this;
        while (true)
        {
            SyntaxCursor? inner = current.ChildNodes().FirstOrDefault(c => c.Node.Span.Start <= offset && offset < c.Node.Span.End);
            if (inner is null)
            {
                return current;
            }

            current = inner;
        }
    }

    public override string ToString() => Node.ToString();
}
