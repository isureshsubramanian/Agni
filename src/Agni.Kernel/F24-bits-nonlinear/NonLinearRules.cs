using System.Numerics;

namespace Agni.Kernel;

internal static class NonLinearRules
{
    public static Node Apply(string rule, Reader reader, Func<Node> fact, Polynomials forms, ref long polyWork)
    {
        if (rule != "plin")
        {
            return rule == "mul" ? Mul(reader, fact) : rule == "sq" ? Square(reader) : DivideByTerm(reader, fact);
        }

        forms.Used = polyWork;
        Node c = Plin(reader, fact, forms);
        polyWork = forms.Used;
        return c;
    }

    private static void Need(bool condition, string rule) =>
        Refusal.Unless(condition, $"the result does not follow by {rule}");

    private static bool ZeroBelow(Node fact) =>
        fact.Kind is Kind.Le or Kind.Lt && fact.A.Kind == Kind.Int && fact.A.Value.IsZero;

    private static Node Mul(Reader reader, Func<Node> fact)
    {
        Node a = fact();
        Node b = fact();
        Node c = reader.Conclusion();
        Refusal.Unless(ZeroBelow(a) && ZeroBelow(b), "mul needs two steps (<= 0 X) or (< 0 X)");
        bool strict = a.Kind == Kind.Lt && b.Kind == Kind.Lt;
        Node product = reader.Build(Kind.Mul, "*", a.B, b.B);
        Node wanted = strict ? reader.Build(Kind.Lt, "<", reader.Number(BigInteger.Zero), product) : reader.Build(Kind.Le, "<=", reader.Number(BigInteger.Zero), product);
        Need(Tree.Same(c, wanted), "mul");
        return c;
    }

    private static Node Square(Reader reader)
    {
        Node t = reader.Term(0);
        Node c = reader.Conclusion();
        Need(Tree.Same(c, reader.Build(Kind.Le, "<=", reader.Number(BigInteger.Zero), reader.Build(Kind.Mul, "*", t, t))), "sq");
        return c;
    }

    private static Node DivideByTerm(Reader reader, Func<Node> fact)
    {
        Node n = fact();
        Node a = reader.Term(0);
        Node c = reader.Conclusion();
        Refusal.Unless(
            Tree.Is(n, Kind.Not, Kind.Eq) && n.A.B.Kind == Kind.Int && n.A.B.Value.IsZero,
            "divt needs a step (not (= b 0))");
        Node b = n.A.A;
        Node zero = reader.Number(BigInteger.Zero);
        Node q = reader.Build(Kind.Div, "/", a, b);
        Node r = reader.Build(Kind.Rem, "%", a, b);
        Node minusB = reader.Build(Kind.Sub, "-", zero, b);
        Node sum = reader.Build(Kind.Eq, "=", a, reader.Build(Kind.Add, "+", reader.Build(Kind.Mul, "*", b, q), r));
        Node positive = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Le, "<=", zero, a), reader.Build(Kind.Le, "<=", zero, r));
        Node negative = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Le, "<=", a, zero), reader.Build(Kind.Le, "<=", r, zero));
        Node above = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Lt, "<", zero, b), reader.Build(Kind.And, "and", reader.Build(Kind.Lt, "<", r, b), reader.Build(Kind.Lt, "<", minusB, r)));
        Node below = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Lt, "<", b, zero), reader.Build(Kind.And, "and", reader.Build(Kind.Lt, "<", b, r), reader.Build(Kind.Lt, "<", r, minusB)));
        Node wanted = reader.Build(Kind.And, "and", sum, reader.Build(Kind.And, "and", positive, reader.Build(Kind.And, "and", negative, reader.Build(Kind.And, "and", above, below))));
        Need(Tree.Same(c, wanted), "divt");
        return c;
    }

    private static Node Plin(Reader reader, Func<Node> fact, Polynomials forms)
    {
        var sum = new Poly();
        do
        {
            Node premise = fact();
            Node factor = reader.Term(0);
            (Poly literal, bool equality) = forms.Literal(premise);
            Poly multiplier = forms.Of(factor, 0);
            if (equality)
            {
                Refusal.Unless(multiplier.Size > 1 || !multiplier.Constant.IsZero, "a plin factor for an equality may not be 0");
            }
            else
            {
                Refusal.Unless(factor.Kind == Kind.Int && factor.Value.Sign > 0, "a plin factor for an inequality must be a whole number above 0");
            }

            forms.Charge(1 + (literal.Size * multiplier.Size));
            foreach ((int[] atoms, BigInteger coefficient) in Poly.Times(multiplier, literal).Terms)
            {
                sum.Add(atoms, coefficient);
            }
        }
        while (!reader.NextIs(":"));

        Node c = reader.Conclusion();
        sum.Checked();
        if (c.Kind == Kind.False)
        {
            Refusal.Unless(!sum.HasAtoms, "the sum still contains unknowns, so it is not a contradiction");
            Refusal.Unless(sum.Constant.Sign > 0, "the sum is not a contradiction: its constant must be above 0");
            return c;
        }

        (Poly claimed, bool claimedEquality) = forms.Literal(c);
        Refusal.Unless(!claimedEquality, "plin may conclude only false or an inequality");
        BigInteger divisor = BigInteger.Zero;
        foreach ((int[] atoms, BigInteger coefficient) in sum.Terms)
        {
            if (atoms.Length > 0)
            {
                divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
            }
        }

        divisor = divisor.IsZero ? BigInteger.One : divisor;
        Refusal.Unless(claimed.Size == sum.Size, "the result does not have the monomials of the sum");
        foreach ((int[] atoms, BigInteger coefficient) in sum.Terms)
        {
            Refusal.Unless(
                atoms.Length == 0 || (claimed.Coefficient(atoms, out BigInteger written) && written == coefficient / divisor),
                $"a coefficient of the result is not the sum's coefficient divided by {divisor}");
        }

        Refusal.Unless(claimed.Constant <= -Linear.FloorDivide(-sum.Constant, divisor), "the result is stronger than the sum allows");
        return c;
    }
}
