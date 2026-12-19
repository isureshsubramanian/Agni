using System.Numerics;

namespace Agni.Algebra;

public sealed record GroebnerLimits(int MaxBasis, int MaxDegree, int MaxSteps)
{
    public static GroebnerLimits Default { get; } = new(200, 12, 50_000);

    public int MaxBits { get; init; } = 13_000;

    public int MaxCofactorDegree { get; init; } = 16;

    public int MaxCofactorTerms { get; init; } = 2_000;
}

public enum GroebnerStop
{
    None,
    Steps,
    BasisSize,
    Degree,
    NumberSize,
    CofactorDegree,
    CofactorSize,
}

public static class GroebnerStopText
{
    public static string Reason(this GroebnerStop stop) => stop switch
    {
        GroebnerStop.None => "the Gröbner search finished",
        GroebnerStop.Steps => "the Gröbner search used up its work budget",
        GroebnerStop.BasisSize => "the Gröbner search reached its limit on the number of polynomials",
        GroebnerStop.Degree => "the Gröbner search reached its degree limit",
        GroebnerStop.NumberSize => "a number in the Gröbner search grew past the kernel's size limit",
        GroebnerStop.CofactorDegree => "a Gröbner cofactor grew past the kernel's degree limit",
        GroebnerStop.CofactorSize => "a Gröbner cofactor grew past the kernel's limit on terms",
        _ => throw new ArgumentOutOfRangeException(nameof(stop), stop, "Unknown Gröbner stop."),
    };
}

public sealed record GroebnerElement(Poly Value, IReadOnlyList<Poly> Cofactors)
{
    public Poly Expand(IReadOnlyList<Poly> equations) => Groebner.Combine(Cofactors, equations);
}

public sealed record GroebnerBasis(
    IReadOnlyList<Poly> Equations,
    IReadOnlyList<GroebnerElement> Elements,
    GroebnerStop Stop,
    int Steps)
{
    public bool IsComplete => Stop == GroebnerStop.None;

    public bool IsWholeRing => Elements.Count == 1 && Elements[0].Value.IsConstant && !Elements[0].Value.IsZero;
}

public enum MembershipOutcome
{
    Member,
    NotMember,
    Unknown,
    CheckFailed,
}

public sealed record IntegerCertificate(BigInteger Multiplier, IReadOnlyList<int> Used, IReadOnlyList<Poly> Factors)
{
    public bool Holds(Poly target, IReadOnlyList<Poly> equations)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(equations);
        if (Multiplier.Sign <= 0 || Factors.Count != Used.Count || !Groebner.ValidUse(Used, equations.Count))
        {
            return false;
        }

        foreach (Poly factor in Factors)
        {
            if (factor.IsZero || factor.Terms.Any(static t => !t.Coefficient.IsInteger))
            {
                return false;
            }
        }

        return target.Scale(Rational.FromInteger(Multiplier)) == Groebner.Combine(Factors, Used, equations);
    }
}

public sealed record MembershipResult(
    MembershipOutcome Outcome,
    Poly Target,
    IReadOnlyList<Poly> Equations,
    IReadOnlyList<int> Used,
    IReadOnlyList<Poly> Cofactors,
    Poly Remainder,
    GroebnerStop Stop,
    int Steps)
{
    public string Reason => Stop.Reason();

    public IntegerCertificate? ToIntegerCertificate()
    {
        if (Outcome != MembershipOutcome.Member)
        {
            return null;
        }

        BigInteger multiplier = BigInteger.One;
        foreach (Poly cofactor in Cofactors)
        {
            BigInteger lcm = cofactor.DenominatorLcm();
            multiplier = multiplier / BigInteger.GreatestCommonDivisor(multiplier, lcm) * lcm;
        }

        BigInteger common = multiplier;
        var scaled = new Poly[Cofactors.Count];
        for (int i = 0; i < scaled.Length; i++)
        {
            scaled[i] = Cofactors[i].Scale(Rational.FromInteger(multiplier));
            foreach (Term term in scaled[i].Terms)
            {
                common = BigInteger.GreatestCommonDivisor(common, term.Coefficient.Numerator);
            }
        }

        if (!common.IsOne)
        {
            Rational shrink = Rational.Create(BigInteger.One, common);
            for (int i = 0; i < scaled.Length; i++)
            {
                scaled[i] = scaled[i].Scale(shrink);
            }

            multiplier /= common;
        }

        var certificate = new IntegerCertificate(multiplier, Used, scaled);
        return certificate.Holds(Target, Equations) ? certificate : null;
    }
}

public static class Groebner
{
    public const long WorkUnit = 4_096;

    public const long WordBits = 64;

    public static GroebnerBasis Basis(IReadOnlyList<Poly> equations, GroebnerLimits? limits = null)
    {
        var run = new Run(Copy(equations), limits ?? GroebnerLimits.Default);
        run.Build();
        return run.ToBasis();
    }

    public static MembershipResult Member(IReadOnlyList<Poly> equations, Poly target, GroebnerLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var run = new Run(Copy(equations), limits ?? GroebnerLimits.Default);
        run.Build();
        return run.Decide(target);
    }

    public static MembershipResult Contradiction(IReadOnlyList<Poly> equations, GroebnerLimits? limits = null) =>
        Member(equations, Poly.One, limits);

    public static Poly Combine(IReadOnlyList<Poly> cofactors, IReadOnlyList<Poly> equations)
    {
        ArgumentNullException.ThrowIfNull(cofactors);
        ArgumentNullException.ThrowIfNull(equations);
        if (cofactors.Count != equations.Count)
        {
            throw new ArgumentException($"There are {cofactors.Count} cofactors for {equations.Count} equations.", nameof(cofactors));
        }

        Poly total = Poly.Zero;
        for (int i = 0; i < cofactors.Count; i++)
        {
            total += cofactors[i] * equations[i];
        }

        return total;
    }

    public static Poly Combine(IReadOnlyList<Poly> cofactors, IReadOnlyList<int> used, IReadOnlyList<Poly> equations)
    {
        ArgumentNullException.ThrowIfNull(cofactors);
        ArgumentNullException.ThrowIfNull(used);
        ArgumentNullException.ThrowIfNull(equations);
        if (cofactors.Count != used.Count || !ValidUse(used, equations.Count))
        {
            throw new ArgumentException($"The {cofactors.Count} cofactors do not match the {used.Count} equations used out of {equations.Count}.", nameof(used));
        }

        Poly total = Poly.Zero;
        for (int i = 0; i < cofactors.Count; i++)
        {
            total += cofactors[i] * equations[used[i]];
        }

        return total;
    }

    internal static bool ValidUse(IReadOnlyList<int> used, int count)
    {
        for (int i = 0; i < used.Count; i++)
        {
            if (used[i] < 0 || used[i] >= count || (i > 0 && used[i] <= used[i - 1]))
            {
                return false;
            }
        }

        return true;
    }

    private static Poly[] Copy(IReadOnlyList<Poly> equations)
    {
        ArgumentNullException.ThrowIfNull(equations);
        var result = new Poly[equations.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = equations[i] ?? throw new ArgumentException($"Equation {i} is missing.", nameof(equations));
        }

        return result;
    }

    private sealed record Part(int Row, Poly Multiplier);

    private sealed record Row(Poly Value, int Sugar, int Input, IReadOnlyList<Part> Parts)
    {
        public Monomial Lead => Value.LeadingMonomial;
    }

    private sealed record Pair(int First, int Second, Monomial Lcm, int Sugar);

    private sealed class PairOrder : IComparer<Pair>
    {
        public static PairOrder Instance { get; } = new();

        public int Compare(Pair? x, Pair? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            if (x.Sugar != y.Sugar)
            {
                return x.Sugar.CompareTo(y.Sugar);
            }

            int order = Monomial.Grevlex.Compare(x.Lcm, y.Lcm);
            if (order != 0)
            {
                return order;
            }

            return x.Second != y.Second ? x.Second.CompareTo(y.Second) : x.First.CompareTo(y.First);
        }
    }

    private sealed record Reduction(Poly Value, int Sugar, IReadOnlyList<Part> Parts);

    private sealed class Run(Poly[] equations, GroebnerLimits limits)
    {
        private readonly List<Row> rows = [];
        private readonly List<int> active = [];
        private readonly PriorityQueue<Pair, Pair> pairs = new(PairOrder.Instance);
        private readonly HashSet<long> pending = [];
        private readonly Dictionary<int, Poly[]> cofactorCache = [];
        private List<int> final = [];
        private int steps;
        private GroebnerStop stop = GroebnerStop.None;

        public void Build()
        {
            for (int i = 0; i < equations.Length; i++)
            {
                if (equations[i].IsZero)
                {
                    continue;
                }

                if (equations[i].TotalDegree > limits.MaxDegree)
                {
                    Finish(GroebnerStop.Degree);
                    return;
                }

                Rational scale = equations[i].LeadingCoefficient.Inverse();
                var row = new Row(equations[i].Scale(scale), equations[i].TotalDegree, i, [new Part(-1, Poly.Constant(scale))]);
                if (!Fits(equations[i]) || !Fits(row.Value))
                {
                    Finish(GroebnerStop.NumberSize);
                    return;
                }

                if (!AddActive(row))
                {
                    Finish(stop);
                    return;
                }

                if (row.Value.IsConstant)
                {
                    final = [rows.Count - 1];
                    return;
                }
            }

            while (pairs.Count > 0)
            {
                Pair pair = TakeBest();
                Row first = rows[pair.First];
                Row second = rows[pair.Second];
                if (pair.Lcm.Degree == first.Lead.Degree + second.Lead.Degree || Chain(pair))
                {
                    continue;
                }

                if (pair.Lcm.Degree > limits.MaxDegree)
                {
                    Finish(GroebnerStop.Degree);
                    return;
                }

                Monomial left = first.Lead.DivideInto(pair.Lcm);
                Monomial right = second.Lead.DivideInto(pair.Lcm);
                Poly value = first.Value.MultiplyTerm(left, Rational.One) - second.Value.MultiplyTerm(right, Rational.One);
                if (!Charge([value]))
                {
                    Finish(stop);
                    return;
                }

                var used = new SortedDictionary<int, List<Term>>
                {
                    [pair.First] = [new Term(left, Rational.One)],
                    [pair.Second] = [new Term(right, Rational.MinusOne)],
                };
                Reduction? reduced = Reduce(value, pair.Sugar, used, active, -1);
                if (reduced is null)
                {
                    Finish(stop);
                    return;
                }

                if (reduced.Value.IsZero)
                {
                    continue;
                }

                Row added = Monic(reduced);
                Poly[]? cofactors = Fits(added.Value) ? Checked(added.Parts) : null;
                if (cofactors is null)
                {
                    Finish(stop == GroebnerStop.None ? GroebnerStop.NumberSize : stop);
                    return;
                }

                if (!AddActive(added))
                {
                    Finish(stop);
                    return;
                }

                cofactorCache[rows.Count - 1] = cofactors;

                if (rows[^1].Value.IsConstant)
                {
                    final = [rows.Count - 1];
                    return;
                }
            }

            Interreduce();
        }

        public GroebnerBasis ToBasis() =>
            new(equations, [.. final.Select(k => new GroebnerElement(rows[k].Value, Cofactors(k)))], stop, steps);

        public MembershipResult Decide(Poly target)
        {
            if (stop == GroebnerStop.Steps)
            {
                return Result(MembershipOutcome.Unknown, target, [], [], target);
            }

            if (!Charge([target]))
            {
                return Result(MembershipOutcome.Unknown, target, [], [], target);
            }

            Reduction? reduced = Reduce(target, target.TotalDegree, new SortedDictionary<int, List<Term>>(), final, -1);
            if (reduced is null)
            {
                return Result(MembershipOutcome.Unknown, target, [], [], target);
            }

            if (!reduced.Value.IsZero)
            {
                MembershipOutcome outcome = stop == GroebnerStop.None ? MembershipOutcome.NotMember : MembershipOutcome.Unknown;
                return Result(outcome, target, [], [], reduced.Value);
            }

            Poly[]? cofactors = Checked(reduced.Parts);
            if (cofactors is null)
            {
                return Result(MembershipOutcome.Unknown, target, [], [], target);
            }

            var used = new List<int>();
            var kept = new List<Poly>();
            for (int i = 0; i < cofactors.Length; i++)
            {
                if (!cofactors[i].IsZero)
                {
                    used.Add(i);
                    kept.Add(-cofactors[i]);
                }
            }

            bool holds = Combine(kept, used, equations) == target;
            return Result(holds ? MembershipOutcome.Member : MembershipOutcome.CheckFailed, target, used, kept, Poly.Zero);
        }

        private MembershipResult Result(MembershipOutcome outcome, Poly target, IReadOnlyList<int> used, IReadOnlyList<Poly> cofactors, Poly remainder) =>
            new(outcome, target, equations, used, cofactors, remainder, stop, steps);

        private Poly[] Zeros()
        {
            var result = new Poly[equations.Length];
            Array.Fill(result, Poly.Zero);
            return result;
        }

        private Poly[] Cofactors(int index)
        {
            if (cofactorCache.TryGetValue(index, out Poly[]? cached))
            {
                return cached;
            }

            Row row = rows[index];
            Poly[] result;
            if (row.Input >= 0)
            {
                result = Zeros();
                result[row.Input] = row.Parts[0].Multiplier;
            }
            else
            {
                result = Expand(row.Parts);
            }

            cofactorCache[index] = result;
            return result;
        }

        private Poly[] Expand(IReadOnlyList<Part> parts)
        {
            Poly[] result = Zeros();
            foreach (Part part in parts)
            {
                Poly[] inner = Cofactors(part.Row);
                for (int i = 0; i < result.Length; i++)
                {
                    if (!inner[i].IsZero)
                    {
                        result[i] += part.Multiplier * inner[i];
                    }
                }
            }

            return result;
        }

        private static long Bits(Rational value) =>
            Math.Max(BigInteger.Abs(value.Numerator).GetBitLength(), value.Denominator.GetBitLength());

        private bool Fits(Poly value)
        {
            foreach (Term term in value.Terms)
            {
                if (Bits(term.Coefficient) > limits.MaxBits)
                {
                    return false;
                }
            }

            return true;
        }

        private bool Charge(IReadOnlyList<Poly> values)
        {
            long size = 0;
            foreach (Poly value in values)
            {
                long widest = 0;
                foreach (Term term in value.Terms)
                {
                    long bits = Bits(term.Coefficient);
                    if (bits > limits.MaxBits)
                    {
                        stop = GroebnerStop.NumberSize;
                        return false;
                    }

                    widest = Math.Max(widest, bits);
                }

                size += value.Terms.Count * widest * widest;
            }

            long units = 1 + (size / (WorkUnit * WordBits));
            if (units > limits.MaxSteps - steps)
            {
                stop = GroebnerStop.Steps;
                return false;
            }

            steps += (int)units;
            return true;
        }

        private Poly[]? Checked(IReadOnlyList<Part> parts)
        {
            Poly[] result = Expand(parts);
            foreach (Poly cofactor in result)
            {
                if (cofactor.TotalDegree > limits.MaxCofactorDegree)
                {
                    stop = GroebnerStop.CofactorDegree;
                    return null;
                }

                if (cofactor.Terms.Count > limits.MaxCofactorTerms)
                {
                    stop = GroebnerStop.CofactorSize;
                    return null;
                }
            }

            return Charge(result) ? result : null;
        }

        private static Row Monic(Reduction reduced)
        {
            Rational scale = reduced.Value.LeadingCoefficient.Inverse();
            return new Row(
                reduced.Value.Scale(scale),
                reduced.Sugar,
                -1,
                [.. reduced.Parts.Select(p => new Part(p.Row, p.Multiplier.Scale(scale)))]);
        }

        private bool AddActive(Row row)
        {
            if (active.Count >= limits.MaxBasis)
            {
                stop = GroebnerStop.BasisSize;
                return false;
            }

            int index = rows.Count;
            rows.Add(row);
            foreach (int k in active)
            {
                Row other = rows[k];
                Monomial lcm = Monomial.Lcm(other.Lead, row.Lead);
                int sugar = Math.Max(
                    other.Sugar + lcm.Degree - other.Lead.Degree,
                    row.Sugar + lcm.Degree - row.Lead.Degree);
                var pair = new Pair(k, index, lcm, sugar);
                pairs.Enqueue(pair, pair);
                pending.Add(Key(k, index));
            }

            active.Add(index);
            return true;
        }

        private Pair TakeBest()
        {
            Pair chosen = pairs.Dequeue();
            pending.Remove(Key(chosen.First, chosen.Second));
            return chosen;
        }

        private bool Chain(Pair pair)
        {
            foreach (int k in active)
            {
                if (k == pair.First || k == pair.Second)
                {
                    continue;
                }

                if (rows[k].Lead.Divides(pair.Lcm)
                    && !pending.Contains(Key(pair.First, k))
                    && !pending.Contains(Key(pair.Second, k)))
                {
                    return true;
                }
            }

            return false;
        }

        private static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        private Reduction? Reduce(Poly start, int sugar, SortedDictionary<int, List<Term>> used, List<int> by, int skip)
        {
            Poly rest = start;
            var kept = new List<Term>();
            while (!rest.IsZero)
            {
                Term lead = rest.LeadingTerm;
                int divisor = -1;
                foreach (int k in by)
                {
                    if (k != skip && rows[k].Lead.Divides(lead.Monomial))
                    {
                        divisor = k;
                        break;
                    }
                }

                if (divisor < 0)
                {
                    kept.Add(lead);
                    rest -= Poly.FromTerm(lead.Monomial, lead.Coefficient);
                    continue;
                }

                Row row = rows[divisor];
                Monomial shift = row.Lead.DivideInto(lead.Monomial);
                Rational factor = lead.Coefficient / row.Value.LeadingCoefficient;
                rest -= row.Value.MultiplyTerm(shift, factor);
                if (!Charge([rest]))
                {
                    return null;
                }
                if (!used.TryGetValue(divisor, out List<Term>? terms))
                {
                    terms = [];
                    used[divisor] = terms;
                }

                terms.Add(new Term(shift, -factor));
                sugar = Math.Max(sugar, shift.Degree + row.Sugar);
            }

            var parts = new List<Part>(used.Count);
            foreach (KeyValuePair<int, List<Term>> entry in used)
            {
                Poly multiplier = Poly.FromTerms(entry.Value);
                if (!multiplier.IsZero)
                {
                    parts.Add(new Part(entry.Key, multiplier));
                }
            }

            return new Reduction(Poly.FromTerms(kept), sugar, parts);
        }

        private void Finish(GroebnerStop reason)
        {
            stop = reason;
            final = [.. active];
        }

        private void Interreduce()
        {
            var minimal = new List<int>();
            foreach (int i in active)
            {
                bool redundant = false;
                foreach (int k in active)
                {
                    if (k != i && rows[k].Lead.Divides(rows[i].Lead) && (rows[k].Lead != rows[i].Lead || k < i))
                    {
                        redundant = true;
                        break;
                    }
                }

                if (!redundant)
                {
                    minimal.Add(i);
                }
            }

            var reduced = new List<int>(minimal.Count);
            foreach (int i in minimal)
            {
                var used = new SortedDictionary<int, List<Term>> { [i] = [new Term(Monomial.One, Rational.One)] };
                Reduction? row = Reduce(rows[i].Value, rows[i].Sugar, used, minimal, i);
                Row? added = row is null ? null : Monic(row);
                Poly[]? cofactors = added is null ? null : Fits(added.Value) ? Checked(added.Parts) : null;
                if (added is null || cofactors is null)
                {
                    Finish(stop == GroebnerStop.None ? GroebnerStop.NumberSize : stop);
                    final = minimal;
                    return;
                }

                rows.Add(added);
                cofactorCache[rows.Count - 1] = cofactors;
                reduced.Add(rows.Count - 1);
            }

            reduced.Sort((a, b) => Monomial.Grevlex.Compare(rows[b].Lead, rows[a].Lead));
            final = reduced;
        }
    }
}
