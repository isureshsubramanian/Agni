using System.Numerics;

namespace Agni.Kernel;

internal static class FloatRules
{
    private static readonly BigInteger Min64 = -BigInteger.Pow(2, 63);

    private static readonly BigInteger Max64 = BigInteger.Pow(2, 63) - 1;

    private static readonly BigInteger PositiveInfinity = BigInteger.Pow(2, 63) - BigInteger.Pow(2, 52);

    private static readonly BigInteger NegativeInfinity = -BigInteger.Pow(2, 52);

    private static readonly BigInteger MaxFinite = PositiveInfinity - 1;

    private static readonly BigInteger MostNegativeFinite = NegativeInfinity - 1;

    private static readonly BigInteger LeastNaN = PositiveInfinity + 1;

    private static readonly BigInteger Unit = BigInteger.Pow(2, 1074);

    private static readonly BigInteger MaxUnits = (BigInteger.Pow(2, 53) - 1) * BigInteger.Pow(2, 2045);

    private static readonly BigInteger Overflow = BigInteger.Pow(2, 2098) - BigInteger.Pow(2, 2044);

    private static readonly BigInteger InfinityValue = BigInteger.Pow(2, 2098);

    private static readonly BigInteger Two53 = BigInteger.Pow(2, 53);

    private static readonly BigInteger Two54 = BigInteger.Pow(2, 54);

    public static Node Apply(string rule, Reader reader)
    {
        var f = new Formulas(reader);
        Node wanted = rule switch
        {
            "fkind" => Facts(f, reader.Term(0)),
            "fspecial" => Special(f, reader.Term(0)),
            "fround" => Round(f, reader.Term(0)),
            "fnear" => Near(f, reader),
            "fmono" => Monotone(f, reader.Term(0), reader.Term(0)),
            _ => Conversions(f, reader.Term(0)),
        };
        Node c = reader.Conclusion();
        Refusal.Unless(Tree.Same(c, wanted), $"the result does not follow by {rule}");
        return c;
    }

    private static Node Facts(Formulas f, Node a)
    {
        Node value = f.Fv(a);
        return f.Implies(
            f.InRange(a),
            f.All(
                f.Or(f.NaN(a), f.Or(f.Fin(a), f.Or(f.PInf(a), f.NInf(a)))),
                f.Implies(f.Fin(a), f.And(f.Le(f.Num(-MaxUnits), value), f.Le(value, f.Num(MaxUnits)))),
                f.Implies(f.PInf(a), f.Eq(value, f.Num(InfinityValue))),
                f.Implies(f.NInf(a), f.Eq(value, f.Num(-InfinityValue))),
                f.Implies(f.NaN(a), f.Eq(value, f.Num(0))),
                f.Implies(f.And(f.Lt(f.Num(0), a), f.Lt(a, f.Num(PositiveInfinity))), f.Lt(f.Num(0), value)),
                f.Implies(f.And(f.Lt(f.Num(Min64), a), f.Lt(a, f.Num(NegativeInfinity))), f.Lt(value, f.Num(0))),
                f.Implies(f.Zero(a), f.Eq(value, f.Num(0))),
                f.Eq(f.Fv(f.Op(Kind.Bxor, "bxor", a, f.Num(Min64))), f.Sub(f.Num(0), value))));
    }

    private static Node Special(Formulas f, Node r)
    {
        Refusal.Unless(
            r.Kind == Kind.Primitive && r.Head is "fadd" or "fsub" or "fmul" or "fdiv" or "frem",
            "fspecial needs an application of fadd, fsub, fmul, fdiv or frem");
        Node a = r.Args[0];
        Node b = r.Args[1];
        Node[] rows = r.Head switch
        {
            "fadd" =>
            [
                f.Implies(f.Or(f.NaN(a), f.NaN(b)), f.NaN(r)),
                f.Implies(f.Or(f.And(f.PInf(a), f.NInf(b)), f.And(f.NInf(a), f.PInf(b))), f.NaN(r)),
                f.Implies(f.And(f.PInf(a), f.Or(f.Fin(b), f.PInf(b))), f.PInf(r)),
                f.Implies(f.And(f.NInf(a), f.Or(f.Fin(b), f.NInf(b))), f.NInf(r)),
                f.Implies(f.And(f.Fin(a), f.PInf(b)), f.PInf(r)),
                f.Implies(f.And(f.Fin(a), f.NInf(b)), f.NInf(r)),
            ],
            "fsub" =>
            [
                f.Implies(f.Or(f.NaN(a), f.NaN(b)), f.NaN(r)),
                f.Implies(f.Or(f.And(f.PInf(a), f.PInf(b)), f.And(f.NInf(a), f.NInf(b))), f.NaN(r)),
                f.Implies(f.And(f.PInf(a), f.Or(f.Fin(b), f.NInf(b))), f.PInf(r)),
                f.Implies(f.And(f.NInf(a), f.Or(f.Fin(b), f.PInf(b))), f.NInf(r)),
                f.Implies(f.And(f.Fin(a), f.PInf(b)), f.NInf(r)),
                f.Implies(f.And(f.Fin(a), f.NInf(b)), f.PInf(r)),
            ],
            "fmul" =>
            [
                f.Implies(f.Or(f.NaN(a), f.NaN(b)), f.NaN(r)),
                f.Implies(f.Or(f.And(f.Inf(a), f.Zero(b)), f.And(f.Zero(a), f.Inf(b))), f.NaN(r)),
                f.Implies(f.Or(f.And(f.Inf(a), f.Or(f.Inf(b), f.Nzf(b))), f.And(f.Nzf(a), f.Inf(b))), f.Inf(r)),
                Sign(f, r, a, b),
            ],
            "fdiv" =>
            [
                f.Implies(f.Or(f.NaN(a), f.NaN(b)), f.NaN(r)),
                f.Implies(f.Or(f.And(f.Inf(a), f.Inf(b)), f.And(f.Zero(a), f.Zero(b))), f.NaN(r)),
                f.Implies(f.Or(f.And(f.Inf(a), f.Fin(b)), f.And(f.Nzf(a), f.Zero(b))), f.Inf(r)),
                f.Implies(f.And(f.Fin(a), f.Inf(b)), f.Zero(r)),
                Sign(f, r, a, b),
            ],
            _ =>
            [
                f.Implies(f.Or(f.NaN(a), f.NaN(b)), f.NaN(r)),
                f.Implies(f.Or(f.Inf(a), f.Zero(b)), f.NaN(r)),
                f.Implies(f.And(f.Fin(a), f.Inf(b)), f.Eq(r, a)),
                f.Implies(
                    f.And(f.Fin(a), f.Nzf(b)),
                    f.All(
                        f.Fin(r),
                        f.Eq(f.Fv(r), f.Op(Kind.Rem, "%", f.Fv(a), f.Fv(b))),
                        f.Implies(f.Le(f.Num(0), a), f.Le(f.Num(0), r)),
                        f.Implies(f.Lt(a, f.Num(0)), f.Lt(r, f.Num(0))))),
            ],
        };
        return f.And(f.InRange(r), f.Implies(f.And(f.InRange(a), f.InRange(b)), f.All(rows)));
    }

    private static Node Sign(Formulas f, Node r, Node a, Node b)
    {
        Node zero = f.Num(0);
        return f.Implies(
            f.Not(f.NaN(r)),
            f.All(
                f.Implies(f.And(f.Le(zero, a), f.Le(zero, b)), f.Le(zero, r)),
                f.Implies(f.And(f.Lt(a, zero), f.Lt(b, zero)), f.Le(zero, r)),
                f.Implies(f.And(f.Le(zero, a), f.Lt(b, zero)), f.Lt(r, zero)),
                f.Implies(f.And(f.Lt(a, zero), f.Le(zero, b)), f.Lt(r, zero))));
    }

    private static Node Round(Formulas f, Node r)
    {
        Exact x = Operation(f, r, "fround");
        Node n = x.N;
        Node d = x.D;
        Node fr = f.Fv(r);
        Node zero = f.Num(0);
        Node errorBound = f.Add(f.Mul(f.Num(2), n), f.Mul(f.Num(Two53), d));
        Node errorBoundNegative = f.Add(f.Mul(f.Num(-2), n), f.Mul(f.Num(Two53), d));
        Node above = f.Mul(f.Num(Two54), f.Sub(f.Mul(d, fr), n));
        Node below = f.Mul(f.Num(Two54), f.Sub(n, f.Mul(d, fr)));
        Node finite = f.All(
            f.Fin(r),
            f.Implies(f.Le(zero, n), f.Le(zero, fr)),
            f.Implies(f.Le(n, zero), f.Le(fr, zero)),
            f.Implies(f.Le(zero, n), f.And(f.Le(above, errorBound), f.Le(below, errorBound))),
            f.Implies(f.Le(n, zero), f.And(f.Le(above, errorBoundNegative), f.Le(below, errorBoundNegative))));
        Node result = f.All(
            f.Implies(f.Le(f.Mul(d, f.Num(Overflow)), n), f.PInf(r)),
            f.Implies(f.Le(n, f.Mul(d, f.Num(-Overflow))), f.NInf(r)),
            f.Implies(f.And(f.Lt(f.Mul(d, f.Num(-Overflow)), n), f.Lt(n, f.Mul(d, f.Num(Overflow)))), finite));
        return x.Fins.Count == 0 ? result : f.Implies(f.All([.. x.Fins]), result);
    }

    private static Node Near(Formulas f, Reader reader)
    {
        Node r = reader.Term(0);
        Node c = reader.Term(0);
        BigInteger k = reader.Integer("a power k from -1100 to 1100");
        Refusal.Unless(k >= -1100 && k <= 1100, $"fnear needs k from -1100 to 1100, not {k}");
        BigInteger s = reader.Integer("a side, 1 or -1");
        Refusal.Unless(s == 1 || s == -1, $"fnear needs the side 1 or -1, not {s}");
        Exact x = Operation(f, r, "fnear");
        Node valueOfC = f.Fv(c);
        Node a = k > 0 ? f.Mul(f.Num(BigInteger.Pow(2, (int)k)), valueOfC) : valueOfC;
        var conditions = new List<Node>(x.Fins) { f.Fin(c) };
        Node lhs = f.Mul(x.D, a);
        Node rhs = x.N;
        Node fr = f.Fv(r);
        if (k > 0)
        {
            conditions.Add(f.Le(f.Num(-MaxUnits), a));
            conditions.Add(f.Le(a, f.Num(MaxUnits)));
        }
        else if (k < 0)
        {
            Node scale = f.Num(BigInteger.Pow(2, (int)-k));
            conditions.Add(f.Eq(f.Op(Kind.Rem, "%", valueOfC, scale), f.Num(0)));
            rhs = f.Mul(scale, x.N);
            fr = f.Mul(scale, fr);
        }

        conditions.Add(s == 1 ? f.Le(lhs, rhs) : f.Le(rhs, lhs));
        Node conclusion = s == 1 ? f.Le(a, fr) : f.Le(fr, a);
        return f.Implies(f.All([.. conditions]), conclusion);
    }

    private static Node Monotone(Formulas f, Node r, Node r2)
    {
        Exact x = Operation(f, r, "fmono");
        Exact y = Operation(f, r2, "fmono");
        Refusal.Unless(string.Equals(r.Head, r2.Head, StringComparison.Ordinal), "fmono needs two applications of the same head");
        var conditions = new List<Node>(x.Fins);
        conditions.AddRange(y.Fins);
        conditions.Add(f.Le(f.Mul(x.N, y.D), f.Mul(y.N, x.D)));
        return f.Implies(f.All([.. conditions]), f.Le(f.Fv(r), f.Fv(r2)));
    }

    private static Node Conversions(Formulas f, Node a)
    {
        Node fromWhole = f.Prim("ffrom", a);
        Node whole = f.Prim("fto", a);
        Node unit = f.Num(Unit);
        Node value = f.Fv(a);
        Node twice = f.Mul(f.Num(2), value);
        Node twiceWhole = f.Mul(f.Num(2), f.Mul(unit, whole));
        Node low = f.Sub(twiceWhole, unit);
        Node high = f.Add(twiceWhole, unit);
        Node exact = f.Implies(
            f.And(f.Le(f.Num(-Two53), a), f.Le(a, f.Num(Two53))),
            f.And(f.Fin(fromWhole), f.Eq(f.Fv(fromWhole), f.Mul(unit, a))));
        Node positive = f.Implies(f.Le(f.Num(0), value), f.And(f.Le(low, twice), f.Lt(twice, high)));
        Node negative = f.Implies(f.Le(value, f.Num(0)), f.And(f.Lt(low, twice), f.Le(twice, high)));
        return f.And(exact, f.Implies(f.Fin(a), f.And(positive, negative)));
    }

    private static Exact Operation(Formulas f, Node r, string rule)
    {
        Refusal.Unless(
            r.Kind == Kind.Primitive && r.Head is "fadd" or "fsub" or "fmul" or "fdiv" or "ffrom",
            $"{rule} needs an application of fadd, fsub, fmul, fdiv or ffrom");
        if (r.Head == "ffrom")
        {
            return new Exact(f.Mul(f.Num(Unit), r.Args[0]), f.Num(1), []);
        }

        Node a = r.Args[0];
        Node b = r.Args[1];
        Node va = f.Fv(a);
        Node vb = f.Fv(b);
        return r.Head switch
        {
            "fadd" => new Exact(f.Add(va, vb), f.Num(1), [f.Fin(a), f.Fin(b)]),
            "fsub" => new Exact(f.Sub(va, vb), f.Num(1), [f.Fin(a), f.Fin(b)]),
            "fmul" => new Exact(f.Mul(va, vb), f.Num(Unit), [f.Fin(a), f.Fin(b)]),
            _ => new Exact(f.Mul(f.Mul(f.Num(Unit), va), vb), f.Mul(vb, vb), [f.Fin(a), f.Fin(b), f.Not(f.Eq(vb, f.Num(0)))]),
        };
    }

    private sealed record Exact(Node N, Node D, IReadOnlyList<Node> Fins);

    private sealed class Formulas(Reader reader)
    {
        public Node Num(BigInteger value) => reader.Number(value);

        public Node Prim(string head, params Node[] args) => reader.Build(Kind.Primitive, head, args);

        public Node Fv(Node v) => Prim("fval", v);

        public Node Op(Kind kind, string head, Node a, Node b) => reader.Build(kind, head, a, b);

        public Node Add(Node a, Node b) => Op(Kind.Add, "+", a, b);

        public Node Sub(Node a, Node b) => Op(Kind.Sub, "-", a, b);

        public Node Mul(Node a, Node b) => Op(Kind.Mul, "*", a, b);

        public Node Eq(Node a, Node b) => Op(Kind.Eq, "=", a, b);

        public Node Le(Node a, Node b) => Op(Kind.Le, "<=", a, b);

        public Node Lt(Node a, Node b) => Op(Kind.Lt, "<", a, b);

        public Node Not(Node a) => reader.Build(Kind.Not, "not", a);

        public Node And(Node a, Node b) => Op(Kind.And, "and", a, b);

        public Node Or(Node a, Node b) => Op(Kind.Or, "or", a, b);

        public Node Implies(Node a, Node b) => Op(Kind.Implies, "implies", a, b);

        public Node Between(BigInteger low, Node v, BigInteger high) => And(Le(Num(low), v), Le(v, Num(high)));

        public Node InRange(Node v) => Between(Min64, v, Max64);

        public Node NaN(Node v) => Or(Between(LeastNaN, v, Max64), Between(NegativeInfinity + 1, v, -1));

        public Node Fin(Node v) => Or(Between(0, v, MaxFinite), Between(Min64, v, MostNegativeFinite));

        public Node Nzf(Node v) => Or(Between(1, v, MaxFinite), Between(Min64 + 1, v, MostNegativeFinite));

        public Node PInf(Node v) => Eq(v, Num(PositiveInfinity));

        public Node NInf(Node v) => Eq(v, Num(NegativeInfinity));

        public Node Inf(Node v) => Or(PInf(v), NInf(v));

        public Node Zero(Node v) => Or(Eq(v, Num(0)), Eq(v, Num(Min64)));

        public Node All(params Node[] parts)
        {
            Node result = parts[^1];
            for (int i = parts.Length - 2; i >= 0; i--)
            {
                result = And(parts[i], result);
            }

            return result;
        }
    }
}
