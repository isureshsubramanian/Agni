using System.Numerics;

namespace Agni.Kernel;

internal static class TextRules
{
    public static Node Apply(string rule, Reader reader)
    {
        var f = new Formulas(reader);
        Node wanted = rule switch
        {
            "tbasic" => Basic(f, reader.Term(0), reader.FreshName()),
            "tjoin" => Join(f, reader.Term(0), reader.Term(0), reader.FreshName()),
            "tpart" => Part(f, reader.Term(0), reader.Term(0), reader.Term(0), reader.FreshName()),
            "tchar" => Char(f, reader.Term(0)),
            "text" => Equal(f, reader.Term(0), reader.Term(0), reader.FreshName()),
            "tord" => Order(f, reader.Term(0), reader.Term(0)),
            _ => Transitive(f, reader.Term(0), reader.Term(0), reader.Term(0)),
        };
        Node c = reader.Conclusion();
        Refusal.Unless(Tree.Same(c, wanted), $"the result does not follow by {rule}");
        return c;
    }

    private static Node Basic(Formulas f, Node t, string i)
    {
        Node length = f.Len(t);
        Node at = f.At(t, f.Name(i));
        return f.All(
            f.Le(f.Num(0), length),
            f.Implies(f.Le(t, f.Num(0)), f.Eq(length, f.Num(0))),
            f.Implies(f.Lt(f.Num(0), t), f.Le(f.Num(1), length)),
            f.Forall(i, f.Implies(f.Inside(i, length), f.And(f.Le(f.Num(0), at), f.Lt(at, f.Num(TextCoding.Points))))),
            f.Forall(i, f.Implies(f.Or(f.Lt(f.Name(i), f.Num(0)), f.Le(length, f.Name(i))), f.Eq(at, f.Num(-1)))));
    }

    private static Node Join(Formulas f, Node a, Node b, string i)
    {
        Node joined = f.Prim("tcat", a, b);
        Node index = f.Name(i);
        return f.All(
            f.Le(f.Num(0), joined),
            f.Eq(f.Len(joined), f.Op(Kind.Add, "+", f.Len(a), f.Len(b))),
            f.Forall(i, f.Implies(f.Inside(i, f.Len(a)), f.Eq(f.At(joined, index), f.At(a, index)))),
            f.Forall(i, f.Implies(f.Inside(i, f.Len(b)), f.Eq(f.At(joined, f.Op(Kind.Add, "+", f.Len(a), index)), f.At(b, index)))));
    }

    private static Node Part(Formulas f, Node t, Node m, Node n, string i)
    {
        Node part = f.Prim("tsub", t, m, n);
        Node size = f.Op(Kind.Sub, "-", n, m);
        Node guard = f.All(f.Le(f.Num(0), m), f.Le(m, n), f.Le(n, f.Len(t)));
        Node body = f.All(
            f.Le(f.Num(0), part),
            f.Eq(f.Len(part), size),
            f.Forall(i, f.Implies(f.Inside(i, size), f.Eq(f.At(part, f.Name(i)), f.At(t, f.Op(Kind.Add, "+", m, f.Name(i)))))));
        return f.Implies(guard, body);
    }

    private static Node Char(Formulas f, Node c)
    {
        Node one = f.Prim("tone", c);
        Node guard = f.And(f.Le(f.Num(0), c), f.Lt(c, f.Num(TextCoding.Points)));
        return f.Implies(guard, f.All(f.Lt(f.Num(0), one), f.Eq(f.Len(one), f.Num(1)), f.Eq(f.At(one, f.Num(0)), c)));
    }

    private static Node Equal(Formulas f, Node a, Node b, string i)
    {
        Node index = f.Name(i);
        Node samePoints = f.Forall(i, f.Implies(f.Inside(i, f.Len(a)), f.Eq(f.At(a, index), f.At(b, index))));
        Node guard = f.All(f.Le(f.Num(0), a), f.Le(f.Num(0), b), f.Eq(f.Len(a), f.Len(b)), samePoints);
        return f.Implies(guard, f.Eq(a, b));
    }

    private static Node Order(Formulas f, Node a, Node b)
    {
        Node ab = f.Prim("tcmp", a, b);
        return f.All(
            f.Le(f.Num(-1), ab),
            f.Le(ab, f.Num(1)),
            f.Eq(ab, f.Op(Kind.Sub, "-", f.Num(0), f.Prim("tcmp", b, a))),
            f.Implies(f.Eq(a, b), f.Eq(ab, f.Num(0))),
            f.Implies(f.All(f.Le(f.Num(0), a), f.Le(f.Num(0), b), f.Eq(ab, f.Num(0))), f.Eq(a, b)));
    }

    private static Node Transitive(Formulas f, Node a, Node b, Node c)
    {
        Node AtMostZero(Node x, Node y) => f.Le(f.Prim("tcmp", x, y), f.Num(0));
        return f.Implies(f.And(AtMostZero(a, b), AtMostZero(b, c)), AtMostZero(a, c));
    }

    private sealed class Formulas(Reader reader)
    {
        public Node Num(BigInteger value) => reader.Number(value);

        public Node Name(string name) => reader.NameNode(name);

        public Node Prim(string head, params Node[] args) => reader.Build(Kind.Primitive, head, args);

        public Node Len(Node t) => Prim("tlen", t);

        public Node At(Node t, Node i) => Prim("tat", t, i);

        public Node Op(Kind kind, string head, Node a, Node b) => reader.Build(kind, head, a, b);

        public Node Eq(Node a, Node b) => reader.Build(Kind.Eq, "=", a, b);

        public Node Le(Node a, Node b) => reader.Build(Kind.Le, "<=", a, b);

        public Node Lt(Node a, Node b) => reader.Build(Kind.Lt, "<", a, b);

        public Node And(Node a, Node b) => reader.Build(Kind.And, "and", a, b);

        public Node Or(Node a, Node b) => reader.Build(Kind.Or, "or", a, b);

        public Node Implies(Node a, Node b) => reader.Build(Kind.Implies, "implies", a, b);

        public Node Forall(string name, Node body) => reader.Build(Kind.Forall, name, body);

        public Node Inside(string i, Node length) => And(Le(Num(0), Name(i)), Lt(Name(i), length));

        public Node All(params Node[] parts)
        {
            Node result = parts[^1];
            for (int k = parts.Length - 2; k >= 0; k--)
            {
                result = And(parts[k], result);
            }

            return result;
        }
    }
}
