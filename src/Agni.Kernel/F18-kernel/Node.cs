using System.Numerics;

namespace Agni.Kernel;

internal enum Kind
{
    Int,
    Name,
    App,
    Add,
    Sub,
    Mul,
    True,
    False,
    Pred,
    Eq,
    Le,
    Lt,
    Not,
    And,
    Or,
    Implies,
    Forall,
    Exists,
    Div,
    Rem,
    Band,
    Bor,
    Bxor,
    Shl,
    Shr,
    Primitive,
}

internal sealed class Node
{
    private HashSet<string>? names;

    public Node(int id, Kind kind, string head, IReadOnlyList<Node> args, BigInteger value)
    {
        Id = id;
        Kind = kind;
        Head = head;
        Args = args;
        Value = value;
        long size = 1;
        foreach (Node arg in args)
        {
            size += arg.Size;
        }

        Size = size;
    }

    public int Id { get; }

    public Kind Kind { get; }

    public string Head { get; }

    public IReadOnlyList<Node> Args { get; }

    public BigInteger Value { get; }

    public long Size { get; }

    public Node A => Args[0];

    public Node B => Args[1];

    public HashSet<string> Names => names ??= Tree.Names(this);

    public bool IsTerm => Kind is Kind.Int or Kind.Name or Kind.App or Kind.Add or Kind.Sub or Kind.Mul or Kind.Div or Kind.Rem or Kind.Band or Kind.Bor or Kind.Bxor or Kind.Shl or Kind.Shr or Kind.Primitive;

    public bool IsBinder => Kind is Kind.Forall or Kind.Exists;

    public bool SameShape(Node other) =>
        Kind == other.Kind
        && string.Equals(Head, other.Head, StringComparison.Ordinal)
        && Value == other.Value
        && Args.Count == other.Args.Count;
}

internal static class Tree
{
    public static void Guard(int depth) =>
        Refusal.Unless(depth <= ProofKernel.MaxDepth, $"formulas may be nested at most {ProofKernel.MaxDepth} deep");

    public static bool Same(Node a, Node b) => a.Id == b.Id;

    public static bool Is(Node node, Kind kind) => node.Kind == kind;

    public static bool Is(Node node, Kind outer, Kind inner) => node.Kind == outer && node.A.Kind == inner;

    public static HashSet<string> Names(Node node)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        AddNames(node, names, 0);
        return names;
    }

    private static void AddNames(Node node, HashSet<string> names, int depth)
    {
        Guard(depth);
        if (node.Kind == Kind.Name)
        {
            names.Add(node.Head);
        }

        foreach (Node arg in node.Args)
        {
            AddNames(arg, names, depth + 1);
        }
    }
}
