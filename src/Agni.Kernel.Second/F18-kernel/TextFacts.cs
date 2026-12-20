using static Agni.Kernel.Second.Node;
using static Agni.Kernel.Second.RuleFormula;

namespace Agni.Kernel.Second;

internal static class TextFacts
{
    private static Node Len(Node t) => Operation("tlen", t);
    private static Node At(Node t, Node i) => Operation("tat", t, i);
    private static Node Compare(Node a, Node b) => Operation("tcmp", a, b);
    private static Node IndexRange(Node i, Node length) => And(Le(Integer(0), i), Lt(i, length));
    private static Node CodePoint(Node c) => And(Le(Integer(0), c), Lt(c, Integer(TextValues.Base)));

    internal static Node Build(string rule, Node a, Node? b, Node? c, string binder) => rule switch
    {
        "tbasic" => Basic(a, Variable(binder)),
        "tjoin" => Join(a, b!, Variable(binder)),
        "tpart" => Part(a, b!, c!, Variable(binder)),
        "tchar" => Character(a),
        "text" => Extensional(a, b!, Variable(binder)),
        "tord" => Order(a, b!),
        "ttrans" => Implies(And(Le(Compare(a, b!), Integer(0)), Le(Compare(b!, c!), Integer(0))),
            Le(Compare(a, c!), Integer(0))),
        _ => throw new InvalidProofException("Unknown text rule."),
    };

    private static Node Basic(Node t, Node i)
    {
        Node zero = Integer(0);
        Node length = Len(t);
        return And(
            Le(zero, length),
            Implies(Le(t, zero), Eq(length, zero)),
            Implies(Lt(zero, t), Le(Integer(1), length)),
            ForAll(i, Implies(IndexRange(i, length), CodePoint(At(t, i)))),
            ForAll(i, Implies(Or(Lt(i, zero), Le(length, i)), Eq(At(t, i), Integer(-1)))));
    }

    private static Node Join(Node a, Node b, Node i)
    {
        Node joined = Operation("tcat", a, b);
        Node leftLength = Len(a);
        Node rightLength = Len(b);
        return And(
            Le(Integer(0), joined),
            Eq(Len(joined), Operation("+", leftLength, rightLength)),
            ForAll(i, Implies(IndexRange(i, leftLength), Eq(At(joined, i), At(a, i)))),
            ForAll(i, Implies(IndexRange(i, rightLength), Eq(At(joined, Operation("+", leftLength, i)), At(b, i)))));
    }

    private static Node Part(Node t, Node m, Node n, Node i)
    {
        Node part = Operation("tsub", t, m, n);
        Node length = Operation("-", n, m);
        return Implies(And(Le(Integer(0), m), Le(m, n), Le(n, Len(t))), And(
            Le(Integer(0), part),
            Eq(Len(part), length),
            ForAll(i, Implies(IndexRange(i, length), Eq(At(part, i), At(t, Operation("+", m, i)))))));
    }

    private static Node Character(Node c)
    {
        Node one = Operation("tone", c);
        Node zero = Integer(0);
        return Implies(CodePoint(c), And(Lt(zero, one), Eq(Len(one), Integer(1)), Eq(At(one, zero), c)));
    }

    private static Node Extensional(Node a, Node b, Node i)
    {
        Node zero = Integer(0);
        return Implies(And(Le(zero, a), Le(zero, b), Eq(Len(a), Len(b)),
            ForAll(i, Implies(IndexRange(i, Len(a)), Eq(At(a, i), At(b, i))))), Eq(a, b));
    }

    private static Node Order(Node a, Node b)
    {
        Node comparison = Compare(a, b);
        Node zero = Integer(0);
        return And(
            Le(Integer(-1), comparison),
            Le(comparison, Integer(1)),
            Eq(comparison, Operation("-", zero, Compare(b, a))),
            Implies(Eq(a, b), Eq(comparison, zero)),
            Implies(And(Le(zero, a), Le(zero, b), Eq(comparison, zero)), Eq(a, b)));
    }
}
