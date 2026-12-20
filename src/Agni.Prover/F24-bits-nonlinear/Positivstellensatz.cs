using System.Globalization;
using System.Numerics;
using Agni.Algebra;
using Agni.Kernel;
using AlgebraTerm = Agni.Algebra.Term;

namespace Agni.Prover;

public enum AlgebraMethod
{
    None,
    Groebner,
    Quadratic,
    Linear,
    SumOfSquares,
}

public sealed record AlgebraLimits
{
    public static AlgebraLimits Default { get; } = SolverBudget.Default.KernelLimits();

    internal long MaxWork { get; init; } = long.MaxValue;

    public required int MaxDegree { get; init; }

    public required int MaxUnknowns { get; init; }

    public required int MaxProducts { get; init; }

    public required int ReductionWork { get; init; }

    public required int LargeNumberBits { get; init; }

    public required int KernelMaxBits { get; init; }

    public required int KernelMaxDigits { get; init; }

    public required int KernelMaxDegree { get; init; }

    public required int KernelMaxMonomials { get; init; }

    public required GroebnerLimits Groebner { get; init; }

    public required SimplexLimits Simplex { get; init; }

    public required SdpLimits Sdp { get; init; }

    public GroebnerLimits KernelBoundGroebner => Groebner with
    {
        MaxBits = Math.Min(Groebner.MaxBits, KernelMaxBits),
        MaxCofactorDegree = Math.Min(Groebner.MaxCofactorDegree, KernelMaxDegree),
        MaxCofactorTerms = Math.Min(Groebner.MaxCofactorTerms, KernelMaxMonomials),
    };
}

public sealed record AlgebraProblem(int Unknowns, IReadOnlyList<Poly> Equations, IReadOnlyList<Poly> Inequalities);

public sealed record PsatzPiece(IReadOnlyList<int> Product, Rational Weight, Poly Base);

public sealed record PsatzCertificate(AlgebraMethod Method, IReadOnlyList<PsatzPiece> Pieces, IReadOnlyList<int> Used, IReadOnlyList<Poly> Cofactors)
{
    public Poly Combination(AlgebraProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Poly total = Poly.One;
        foreach (PsatzPiece piece in Pieces)
        {
            total += (piece.Base * piece.Base * Positivstellensatz.ProductOf(problem, piece.Product)).Scale(piece.Weight);
        }

        for (int i = 0; i < Used.Count; i++)
        {
            total -= Cofactors[i] * problem.Equations[Used[i]];
        }

        return total;
    }

    public bool Holds(AlgebraProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return Pieces.All(static p => p.Weight.Sign > 0 && !p.Base.IsZero && p.Product.Count <= 2)
            && Pieces.All(p => p.Product.All(i => i >= 0 && i < problem.Inequalities.Count))
            && Cofactors.Count == Used.Count
            && Cofactors.All(static c => !c.IsZero)
            && Used.All(i => i >= 0 && i < problem.Equations.Count)
            && Combination(problem).IsZero;
    }
}

public sealed record AlgebraSearch(PsatzCertificate? Certificate, string Reason, long Steps)
{
    public bool Found => Certificate is not null;
}

public static class Positivstellensatz
{
    public const string NoCertificate = "the algebra solver found no proof of this shape";

    public const string OutOfSteps = SolverReason.OutOfSteps;

    public static string TooManyUnknowns(int unknowns, int most) => SolverReason.TooManyUnknowns(unknowns, most);

    public static Poly ProductOf(AlgebraProblem problem, IReadOnlyList<int> product)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(product);
        Poly result = Poly.One;
        foreach (int index in product)
        {
            result *= problem.Inequalities[index];
        }

        return result;
    }

    public static AlgebraSearch Search(AlgebraProblem problem, AlgebraLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(limits);
        if (problem.Unknowns > limits.MaxUnknowns)
        {
            return new AlgebraSearch(null, TooManyUnknowns(problem.Unknowns, limits.MaxUnknowns), 0);
        }

        var run = new Run(problem, limits, cancellationToken);
        try
        {
            PsatzCertificate? found = run.Find();
            return new AlgebraSearch(found, found is null ? run.Reason : "proved", run.Steps);
        }
        catch (OutOfBudget)
        {
            return new AlgebraSearch(null, OutOfSteps, run.Steps);
        }
    }

    private sealed record Block(IReadOnlyList<int> Product, Poly Factor, List<Monomial> Basis);

    private sealed record Entry(int Block, int Row, int Column, Rational Value);

    private sealed class Run(AlgebraProblem problem, AlgebraLimits limits, CancellationToken cancellationToken)
    {
        private const int NumericWorkPerUnit = 128;

        private long Remaining => limits.MaxWork - Steps;

        private readonly List<Poly> reducers = [];

        private bool wholeRing;

        private int[]? reducedDegrees;

        private long reductions;

        public string Reason { get; private set; } = NoCertificate;

        public long Steps { get; private set; }

        public PsatzCertificate? Find()
        {
            if (problem.Equations.Count > 0 && !Reduce())
            {
                return null;
            }

            if (wholeRing)
            {
                return Finish(AlgebraMethod.Groebner, []);
            }

            if (problem.Equations.Count == 0 && Quadratic() is PsatzCertificate quadratic)
            {
                return quadratic;
            }

            List<IReadOnlyList<int>> products = Products();
            if (products.Count + 1 > Math.Min(limits.MaxProducts, limits.Simplex.MaxColumns))
            {
                Reason = "too many products of facts for the algebra solver: " + products.Count.ToString(CultureInfo.InvariantCulture) + " (most " + Math.Min(limits.MaxProducts, limits.Simplex.MaxColumns).ToString(CultureInfo.InvariantCulture) + ")";
                return null;
            }

            if (Linear(products) is PsatzCertificate linear)
            {
                return linear;
            }

            int highest = Math.Max(1, Enumerable.Range(0, problem.Inequalities.Count).Select(DegreeOf).DefaultIfEmpty(1).Max());
            int lowest = 2 * ((highest + 1) / 2);
            if (lowest > limits.MaxDegree)
            {
                Reason = SolverReason.TooLarge;
                return null;
            }

            for (int degree = lowest; degree <= limits.MaxDegree; degree += 2)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Squares(products, degree / 2) is PsatzCertificate squares)
                {
                    return squares;
                }
            }

            return null;
        }

        private bool Reduce()
        {
            GroebnerLimits groebner = limits.KernelBoundGroebner;
            GroebnerBasis basis = Groebner.Basis(problem.Equations, groebner with { MaxSteps = (int)Math.Min(groebner.MaxSteps, Remaining) });
            Spend(basis.Steps);
            if (basis.Stop == GroebnerStop.Steps)
            {
                Reason = OutOfSteps;
                return false;
            }

            foreach (GroebnerElement element in basis.Elements)
            {
                if (element.Value.IsZero)
                {
                    continue;
                }

                if (element.Value.IsConstant)
                {
                    wholeRing = true;
                }

                reducers.Add(element.Value);
            }

            return true;
        }

        private int DegreeOf(int inequality)
        {
            if (reducedDegrees is null)
            {
                reducedDegrees = new int[problem.Inequalities.Count];
                for (int i = 0; i < reducedDegrees.Length; i++)
                {
                    reducedDegrees[i] = Math.Max(0, Math.Min(problem.Inequalities[i].TotalDegree, Normal(problem.Inequalities[i]).TotalDegree));
                }
            }

            return reducedDegrees[inequality];
        }

        private Poly Normal(Poly value)
        {
            if (reducers.Count == 0 || value.IsZero)
            {
                return value;
            }

            var kept = new List<AlgebraTerm>();
            Poly rest = value;
            while (!rest.IsZero)
            {
                Reduction();
                AlgebraTerm lead = rest.LeadingTerm;
                Poly? divisor = reducers.FirstOrDefault(r => r.LeadingMonomial.Divides(lead.Monomial));
                if (divisor is null)
                {
                    kept.Add(lead);
                    rest -= Poly.FromTerm(lead.Monomial, lead.Coefficient);
                }
                else
                {
                    rest -= divisor.MultiplyTerm(divisor.LeadingMonomial.DivideInto(lead.Monomial), lead.Coefficient / divisor.LeadingCoefficient);
                }
            }

            return Poly.FromTerms(kept);
        }

        private void Spend(long units)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (units > Remaining)
            {
                Steps = limits.MaxWork;
                throw new OutOfBudget(OutOfSteps);
            }

            Steps += units;
        }

        private void Reduction()
        {
            Spend(1);
            if (++reductions > limits.ReductionWork)
            {
                throw new OutOfBudget(OutOfSteps);
            }
        }

        private PsatzCertificate? Quadratic()
        {
            for (int j = 0; j < problem.Inequalities.Count; j++)
            {
                Poly negated = -problem.Inequalities[j];
                if (negated.TotalDegree != 2)
                {
                    continue;
                }

                QuadraticSquares? squares = Ldl.SumOfSquares(negated);
                if (squares is null)
                {
                    continue;
                }

                Rational leftover = Rational.Zero;
                var pieces = new List<PsatzPiece>();
                foreach (WeightedSquare square in squares.Squares)
                {
                    if (square.Base.IsConstant)
                    {
                        leftover += square.Weight * square.Base.ConstantTerm * square.Base.ConstantTerm;
                    }
                }

                if (leftover.Sign <= 0)
                {
                    continue;
                }

                Rational scale = leftover.Inverse();
                foreach (WeightedSquare square in squares.Squares.Where(static s => !s.Base.IsConstant))
                {
                    pieces.Add(new PsatzPiece([], square.Weight * scale, square.Base));
                }

                pieces.Add(new PsatzPiece([j], scale, Poly.One));
                if (Finish(AlgebraMethod.Quadratic, pieces) is PsatzCertificate found)
                {
                    return found;
                }
            }

            return null;
        }

        private List<IReadOnlyList<int>> Products()
        {
            var products = new List<IReadOnlyList<int>>();
            int count = problem.Inequalities.Count;
            for (int i = 0; i < count; i++)
            {
                if (DegreeOf(i) <= limits.MaxDegree)
                {
                    products.Add([i]);
                }
            }

            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    if (DegreeOf(i) + DegreeOf(j) <= limits.MaxDegree)
                    {
                        products.Add([i, j]);
                    }
                }
            }

            return products;
        }

        private PsatzCertificate? Linear(List<IReadOnlyList<int>> products)
        {
            if (products.Count == 0)
            {
                return null;
            }

            var columns = new List<Poly>(products.Count);
            var rows = new SortedSet<Monomial>(Monomial.Grevlex) { Monomial.One };
            foreach (IReadOnlyList<int> product in products)
            {
                Poly column = Normal(ProductOf(problem, product));
                columns.Add(column);
                foreach (AlgebraTerm term in column.Terms)
                {
                    rows.Add(term.Monomial);
                }
            }

            long pivotWork = Math.Max(1, (2L * rows.Count + products.Count + 1) * (rows.Count + 1) / NumericWorkPerUnit);
            Spend(pivotWork);
            var constraints = new List<LinearConstraint>(rows.Count);
            foreach (Monomial row in rows)
            {
                Rational[] coefficients = [.. columns.Select(c => c.CoefficientOf(row))];
                constraints.Add(row.IsOne
                    ? new LinearConstraint(coefficients, Relation.AtMost, Rational.MinusOne)
                    : new LinearConstraint(coefficients, Relation.Equal, Rational.Zero));
            }

            var simplex = limits.Simplex with { MaxSteps = (int)Math.Min(limits.Simplex.MaxSteps, Remaining / pivotWork) };
            LpResult result = Simplex.Solve(new LinearProgram(products.Count, constraints), simplex);
            Spend(result.Steps * pivotWork);
            if (result.Status == LpStatus.OutOfSteps)
            {
                throw new OutOfBudget(OutOfSteps);
            }

            if (result.Status is not (LpStatus.Feasible or LpStatus.Optimal) || result.Point is null)
            {
                return null;
            }

            var pieces = new List<PsatzPiece>();
            for (int k = 0; k < products.Count; k++)
            {
                if (result.Point[k].Sign > 0)
                {
                    pieces.Add(new PsatzPiece(products[k], result.Point[k], Poly.One));
                }
            }

            return Finish(AlgebraMethod.Linear, pieces);
        }

        private PsatzCertificate? Squares(List<IReadOnlyList<int>> products, int half)
        {
            var blocks = new List<Block>();
            foreach (IReadOnlyList<int> product in products.Prepend([]))
            {
                Poly factor = ProductOf(problem, product);
                int room = (2 * half) - product.Sum(DegreeOf);
                if (room >= 0)
                {
                    blocks.Add(new Block(product, factor, Monomials(problem.Unknowns, room / 2)));
                }
            }

            var rows = new SortedDictionary<Monomial, List<Entry>>(Monomial.Grevlex) { [Monomial.One] = [] };
            for (int b = 0; b < blocks.Count; b++)
            {
                Block block = blocks[b];
                for (int i = 0; i < block.Basis.Count; i++)
                {
                    for (int j = i; j < block.Basis.Count; j++)
                    {
                        Spend(1);
                        Poly contribution = Normal(Poly.FromTerm(block.Basis[i] * block.Basis[j], Rational.One) * block.Factor);
                        foreach (AlgebraTerm term in contribution.Terms)
                        {
                            if (!rows.TryGetValue(term.Monomial, out List<Entry>? entries))
                            {
                                entries = [];
                                rows.Add(term.Monomial, entries);
                            }

                            entries.Add(new Entry(b, i, j, term.Coefficient));
                        }
                    }
                }
            }

            HashSet<(int Block, int Index)> removed = Prune(rows);
            var keptIndex = new List<int[]>();
            var sizes = new List<int>();
            var blockOf = new int[blocks.Count];
            for (int b = 0; b < blocks.Count; b++)
            {
                int[] map = new int[blocks[b].Basis.Count];
                int next = 0;
                for (int i = 0; i < map.Length; i++)
                {
                    map[i] = removed.Contains((b, i)) ? -1 : next++;
                }

                keptIndex.Add(map);
                blockOf[b] = next == 0 ? -1 : sizes.Count;
                if (next > 0)
                {
                    sizes.Add(next);
                }
            }

            var constraints = new List<SdpConstraint>();
            foreach ((Monomial monomial, List<Entry> entries) in rows)
            {
                var kept = new List<SdpEntry>();
                foreach (Entry entry in entries)
                {
                    int row = keptIndex[entry.Block][entry.Row];
                    int column = keptIndex[entry.Block][entry.Column];
                    if (row >= 0 && column >= 0)
                    {
                        kept.Add(new SdpEntry(blockOf[entry.Block], row, column, entry.Value));
                    }
                }

                Rational right = monomial.IsOne ? Rational.MinusOne : Rational.Zero;
                if (kept.Count == 0 && !right.IsZero)
                {
                    return null;
                }

                if (kept.Count > 0)
                {
                    constraints.Add(new SdpConstraint(kept, right));
                }
            }

            if (sizes.Count == 0)
            {
                return null;
            }

            long sdpWork = Math.Min(limits.Sdp.MaxWork / NumericWorkPerUnit, Remaining) * NumericWorkPerUnit;
            var sdp = limits.Sdp with { MaxWork = sdpWork, MaxExactWork = Math.Min(limits.Sdp.MaxExactWork, Remaining) };
            RoundingSearch search = Rounding.Search(new SdpProblem(sizes, constraints), sdp);
            Spend(search.Iterations + (search.Work / NumericWorkPerUnit) + search.ExactWork);
            if (search.Solution is null)
            {
                Reason = search.Reason;
                return null;
            }

            var pieces = new List<PsatzPiece>();
            for (int b = 0; b < blocks.Count; b++)
            {
                if (blockOf[b] < 0)
                {
                    continue;
                }

                List<Monomial> basis = [.. blocks[b].Basis.Where((_, i) => keptIndex[b][i] >= 0)];
                LdlResult factor = search.Solution.Factors[blockOf[b]];
                for (int k = 0; k < basis.Count; k++)
                {
                    if (factor.Diagonal[k].IsZero)
                    {
                        continue;
                    }

                    var terms = new List<AlgebraTerm>();
                    for (int i = k; i < basis.Count; i++)
                    {
                        terms.Add(new AlgebraTerm(basis[i], factor.Lower[i][k]));
                    }

                    pieces.Add(new PsatzPiece(blocks[b].Product, factor.Diagonal[k], Poly.FromTerms(terms)));
                }
            }

            return Finish(AlgebraMethod.SumOfSquares, pieces);
        }

        private static HashSet<(int Block, int Index)> Prune(SortedDictionary<Monomial, List<Entry>> rows)
        {
            var removed = new HashSet<(int Block, int Index)>();
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach ((Monomial monomial, List<Entry> entries) in rows)
                {
                    if (monomial.IsOne)
                    {
                        continue;
                    }

                    List<Entry> live = [.. entries.Where(e => !removed.Contains((e.Block, e.Row)) && !removed.Contains((e.Block, e.Column)))];
                    if (live.Count == 0 || live.Any(static e => e.Row != e.Column) || live.Select(static e => e.Value.Sign).Distinct().Count() != 1)
                    {
                        continue;
                    }

                    foreach (Entry entry in live)
                    {
                        changed |= removed.Add((entry.Block, entry.Row));
                    }
                }
            }

            return removed;
        }

        private PsatzCertificate? Finish(AlgebraMethod method, List<PsatzPiece> pieces)
        {
            Poly total = Poly.One;
            foreach (PsatzPiece piece in pieces)
            {
                total += (piece.Base * piece.Base * ProductOf(problem, piece.Product)).Scale(piece.Weight);
            }

            IReadOnlyList<int> used = [];
            IReadOnlyList<Poly> cofactors = [];
            if (!total.IsZero)
            {
                if (problem.Equations.Count == 0)
                {
                    Reason = "the algebra solver's answer did not add up (solver fault)";
                    return null;
                }

                MembershipResult member = Groebner.Member(problem.Equations, total, limits.KernelBoundGroebner);
                Spend(member.Steps);
                if (member.Outcome != MembershipOutcome.Member)
                {
                    Reason = member.Outcome == MembershipOutcome.Unknown ? member.Reason : NoCertificate;
                    return null;
                }

                used = member.Used;
                cofactors = member.Cofactors;
            }

            var certificate = new PsatzCertificate(method, pieces, used, cofactors);
            if (!certificate.Holds(problem))
            {
                Reason = "the algebra solver's answer did not add up (solver fault)";
                return null;
            }

            return certificate;
        }

        private static List<Monomial> Monomials(int unknowns, int degree)
        {
            var result = new List<Monomial>();
            var exponents = new int[unknowns];
            Enumerate(0, 0);
            result.Sort(Monomial.Grevlex);
            return result;

            void Enumerate(int v, int used)
            {
                if (v == unknowns)
                {
                    result.Add(Monomial.FromExponents(exponents));
                    return;
                }

                for (int e = 0; used + e <= degree; e++)
                {
                    exponents[v] = e;
                    Enumerate(v + 1, used + e);
                }

                exponents[v] = 0;
            }
        }
    }

    internal static BigInteger Lcm(BigInteger a, BigInteger b) => a / BigInteger.GreatestCommonDivisor(a, b) * b;
}
