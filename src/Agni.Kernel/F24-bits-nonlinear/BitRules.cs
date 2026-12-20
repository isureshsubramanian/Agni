using System.Numerics;

namespace Agni.Kernel;

internal static class BitRules
{
    public static Node Apply(string rule, Reader reader, Func<Node> fact, ref long polyWork)
    {
        switch (rule)
        {
            case "bits":
            {
                Node a = reader.Term(0);
                Node b = reader.Term(0);
                int k = Factor(reader, 1, 64, rule);
                return Expect(reader, rule, Bits(reader, a, b, k));
            }

            case "mask":
            {
                Node a = reader.Term(0);
                int k = Factor(reader, 1, 63, rule);
                return Expect(reader, rule, Mask(reader, a, k));
            }

            case "field":
            {
                Node a = reader.Term(0);
                int j = Factor(reader, 1, 62, rule);
                int k = Factor(reader, j + 1, 63, rule);
                Node c = Num(reader, Power(k) - Power(j));
                Node low = Build(reader, Kind.Sub, Build(reader, Kind.Band, a, Num(reader, Power(k) - 1)), Build(reader, Kind.Band, a, Num(reader, Power(j) - 1)));
                return Expect(reader, rule, Build(reader, Kind.Eq, Build(reader, Kind.Band, a, c), low));
            }

            case "shift":
            {
                Node a = reader.Term(0);
                int k = Factor(reader, 0, 63, rule);
                Node shl = Build(reader, Kind.Shl, a, Num(reader, k));
                Node window = Build(reader, Kind.And, Build(reader, Kind.Le, Num(reader, -Power(63 - k)), a), Build(reader, Kind.Le, a, Num(reader, Power(63 - k) - 1)));
                Node exact = Build(reader, Kind.Implies, window, Build(reader, Kind.Eq, shl, Build(reader, Kind.Mul, Num(reader, Power(k)), a)));
                Node range = Build(reader, Kind.And, Build(reader, Kind.Le, Num(reader, -Power(63)), shl), Build(reader, Kind.Le, shl, Num(reader, Power(63) - 1)));
                return Expect(reader, rule, Build(reader, Kind.And, exact, range));
            }

            case "eval":
            {
                Node t = reader.Term(0);
                Node c = reader.Conclusion();
                Charge(ref polyWork, t.Size);
                BigInteger v = Evaluator.Value(t, new Dictionary<string, BigInteger>(StringComparer.Ordinal));
                Refusal.Unless(c.Kind == Kind.Eq && Tree.Same(c.A, t) && c.B.Kind == Kind.Int && c.B.Value == v, $"the result does not follow by eval: it must be (= t v) with v the integer word {v}");
                return c;
            }

            default:
                return Cases(reader, fact, ref polyWork);
        }
    }

    private static Node Cases(Reader reader, Func<Node> fact, ref long polyWork)
    {
        var cited = new List<Node>();
        while (!reader.NextIs(":"))
        {
            cited.Add(fact());
        }

        Node c = reader.Conclusion();
        Refusal.Unless(cited.Count is 2 or 4 or 6, "cases needs two, four or six step references");
        var names = new List<string>();
        var lows = new List<BigInteger>();
        var counts = new List<BigInteger>();
        BigInteger combinations = 1;
        for (int i = 0; i < cited.Count; i += 2)
        {
            Node lo = cited[i];
            Node hi = cited[i + 1];
            Refusal.Unless(
                lo.Kind == Kind.Le && lo.A.Kind == Kind.Int && lo.B.Kind == Kind.Name && hi.Kind == Kind.Le && hi.B.Kind == Kind.Int && Tree.Same(lo.B, hi.A),
                "cases needs pairs of steps (<= l x) and (<= x h), in this order, where l and h are integer words and x is a name");
            Refusal.Unless(!names.Contains(lo.B.Head, StringComparer.Ordinal), $"cases names '{lo.B.Head}' twice");
            BigInteger count = hi.B.Value - lo.A.Value + 1;
            Refusal.Unless(count >= 1, $"the range of '{lo.B.Head}' is empty");
            names.Add(lo.B.Head);
            lows.Add(lo.A.Value);
            counts.Add(count);
            combinations *= count;
        }

        Refusal.Unless(combinations <= ProofKernel.MaxCases, $"cases may try at most {ProofKernel.MaxCases} combinations; this step has {combinations}");
        Charge(ref polyWork, (long)combinations * c.Size);
        var values = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        for (long n = 0; n < (long)combinations; n++)
        {
            long rest = n;
            for (int i = 0; i < names.Count; i++)
            {
                values[names[i]] = lows[i] + (rest % (long)counts[i]);
                rest /= (long)counts[i];
            }

            Refusal.Unless(Evaluator.Truth(c, values), $"the result is false when {string.Join(", ", names.Select(x => x + " = " + values[x]))}");
        }

        return c;
    }

    private static void Charge(ref long polyWork, long charge)
    {
        polyWork += charge;
        Refusal.Unless(polyWork <= ProofKernel.PolyWorkLimit, $"the polynomial work limit of {ProofKernel.PolyWorkLimit} is used up");
    }

    private static int Factor(Reader reader, int least, int most, string rule)
    {
        BigInteger k = reader.Integer("a whole-number factor");
        Refusal.Unless(k >= least && k <= most, $"{rule} needs a factor from {least} to {most} here, not {k}");
        return (int)k;
    }

    private static Node Expect(Reader reader, string rule, Node wanted)
    {
        Node c = reader.Conclusion();
        Refusal.Unless(Tree.Same(c, wanted), $"the result does not follow by {rule}");
        return c;
    }

    private static Node Bits(Reader reader, Node a, Node b, int k)
    {
        Node zero = Num(reader, 0);
        Node p = Num(reader, Power(k));
        Node m = Num(reader, Power(k) - 1);
        Node and = Build(reader, Kind.Band, a, b);
        Node xor = Build(reader, Kind.Bxor, a, b);
        Node f1 = Build(reader, Kind.Eq, Build(reader, Kind.Add, a, b), Build(reader, Kind.Add, xor, Build(reader, Kind.Mul, Num(reader, 2), and)));
        Node f2 = Build(reader, Kind.Eq, Build(reader, Kind.Bor, a, b), Build(reader, Kind.Add, xor, and));
        Node f3 = Build(reader, Kind.Implies, Build(reader, Kind.Le, zero, a), Build(reader, Kind.And, Build(reader, Kind.Le, zero, and), Build(reader, Kind.Le, and, a)));
        Node f4 = Build(reader, Kind.Implies, Build(reader, Kind.Le, zero, b), Build(reader, Kind.And, Build(reader, Kind.Le, zero, and), Build(reader, Kind.Le, and, b)));
        Node f5 = Build(reader, Kind.Implies, Build(reader, Kind.And, Build(reader, Kind.Le, zero, a), Build(reader, Kind.Le, zero, b)), Build(reader, Kind.Le, zero, xor));
        Node f6 = Build(reader, Kind.Implies, Build(reader, Kind.And, Build(reader, Kind.Lt, a, zero), Build(reader, Kind.Lt, b, zero)), Build(reader, Kind.Lt, and, zero));
        Node small = Build(reader, Kind.And, Build(reader, Kind.Le, zero, a), Build(reader, Kind.And, Build(reader, Kind.Lt, a, p), Build(reader, Kind.And, Build(reader, Kind.Le, zero, b), Build(reader, Kind.Lt, b, p))));
        Node f7 = Build(reader, Kind.Implies, small, Build(reader, Kind.And, Build(reader, Kind.Lt, Build(reader, Kind.Bor, a, b), p), Build(reader, Kind.Lt, xor, p)));
        Node apart = Build(reader, Kind.And, Build(reader, Kind.Eq, Build(reader, Kind.Band, a, m), zero), Build(reader, Kind.And, Build(reader, Kind.Le, zero, b), Build(reader, Kind.Le, b, m)));
        Node f8 = Build(reader, Kind.Implies, apart, Build(reader, Kind.Eq, and, zero));
        Node[] all = [f1, f2, f3, f4, f5, f6, f7];
        Node result = f8;
        for (int i = all.Length - 1; i >= 0; i--)
        {
            result = Build(reader, Kind.And, all[i], result);
        }

        return result;
    }

    private static Node Mask(Reader reader, Node a, int k)
    {
        Node m = Num(reader, Power(k) - 1);
        Node low = Build(reader, Kind.Band, a, m);
        Node split = Build(reader, Kind.Eq, a, Build(reader, Kind.Add, Build(reader, Kind.Mul, Num(reader, Power(k)), Build(reader, Kind.Shr, a, Num(reader, k))), low));
        Node high = Build(reader, Kind.Eq, Build(reader, Kind.Band, a, Num(reader, -Power(k))), Build(reader, Kind.Sub, a, low));
        Node bounds = Build(reader, Kind.And, Build(reader, Kind.Le, Num(reader, 0), low), Build(reader, Kind.And, Build(reader, Kind.Le, low, m), high));
        return Build(reader, Kind.And, split, bounds);
    }

    private static BigInteger Power(int k) => BigInteger.Pow(2, k);

    private static Node Num(Reader reader, BigInteger value) => reader.Number(value);

    private static Node Build(Reader reader, Kind kind, Node a, Node b) => reader.Build(kind, Head(kind), a, b);

    private static string Head(Kind kind) =>
        kind switch
        {
            Kind.Add => "+",
            Kind.Sub => "-",
            Kind.Mul => "*",
            Kind.Eq => "=",
            Kind.Le => "<=",
            Kind.Lt => "<",
            Kind.And => "and",
            Kind.Implies => "implies",
            Kind.Band => "band",
            Kind.Bor => "bor",
            Kind.Bxor => "bxor",
            Kind.Shl => "shl",
            _ => "shr",
        };
}
