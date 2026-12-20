using System.Numerics;

namespace Agni.Algebra;

public sealed record ExactSdpSolution(
    IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> Blocks,
    IReadOnlyList<LdlResult> Factors,
    BigInteger Denominator,
    int Iteration);

public sealed record RoundingSearch(SdpOutcome Outcome, string Reason, ExactSdpSolution? Solution, int Iterations, int ExactChecks, long Work)
{
    public long ExactWork { get; init; }
}

public static class Rounding
{
    public const double ResidualForRounding = 1e-3;

    public static IReadOnlyList<BigInteger> Denominators { get; } =
    [
        1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 64, 128, 256, 1024, 4096, 65536, 1048576, 16777216, 1073741824,
    ];

    public static Rational FromDouble(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException($"{value} is not a finite number.", nameof(value));
        }

        long bits = BitConverter.DoubleToInt64Bits(value);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= 1L << 52;
        }

        int power = exponent - 1075;
        BigInteger numerator = negative ? -(BigInteger)mantissa : mantissa;
        return power >= 0
            ? Rational.FromInteger(numerator << power)
            : Rational.Create(numerator, BigInteger.One << -power);
    }

    public static Rational Nearest(double value, BigInteger denominator)
    {
        if (denominator.Sign <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(denominator), "The denominator must be positive.");
        }

        Rational d = Rational.FromInteger(denominator);
        Rational half = Rational.Create(BigInteger.One, 2);
        return Rational.Create(((FromDouble(value) * d) + half).Floor(), denominator);
    }

    public static IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>>? Project(SdpProblem problem, IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> blocks)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(blocks);
        return new Projector(problem, ExactMeter.Unlimited()).Apply(blocks);
    }

    public static ExactSdpSolution? TryExact(SdpProblem problem, IReadOnlyList<double[][]> x, BigInteger denominator, int iteration)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ExactMeter meter = ExactMeter.Unlimited();
        return TryExact(new Projector(problem, meter), problem, x, denominator, iteration, meter);
    }

    private const string Contradiction = "the conditions on the squares contradict each other";

    private const string RoundingWorkSpent = "the algebra solver ran out of steps (exact rounding work)";

    public static RoundingSearch Search(SdpProblem problem, SdpLimits limits)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(limits);
        if (problem.Constraints.Any(static c => c.Entries.Count == 0 && !c.RightSide.IsZero))
        {
            return new RoundingSearch(SdpOutcome.NotRepresentable, Contradiction, null, 0, 0, 0);
        }

        var meter = new ExactMeter(limits.MaxExactWork);
        SmallerBasis current = SmallerBasis.Whole(problem);
        Attempt first = Try(problem, limits, meter);
        int iterations = first.Iterations;
        int checks = first.Checks;
        long work = first.Work;
        if (first.Found is not null)
        {
            return new RoundingSearch(SdpOutcome.Found, "found", first.Found, iterations, checks, work) { ExactWork = meter.Used };
        }

        Attempt latest = first;
        for (int retry = 0; retry < limits.SmallerBasisRetries && latest.Closest is not null && !meter.Spent && !latest.Contradicts && work < limits.MaxWork; retry++)
        {
            SmallerBasis? smaller = current.Shrink(latest.Closest, meter.Charge);
            if (smaller is null || meter.Spent)
            {
                break;
            }

            latest = Try(smaller.Problem, limits with { MaxWork = limits.MaxWork - work }, meter);
            iterations += latest.Iterations;
            checks += latest.Checks;
            work += latest.Work;
            if (latest.Found is not null)
            {
                ExactSdpSolution whole = smaller.Expand(problem.BlockSizes, latest.Found);
                return new RoundingSearch(SdpOutcome.Found, "found", whole, iterations, checks, work) { ExactWork = meter.Used };
            }

            current = smaller;
        }

        if (meter.Spent)
        {
            return new RoundingSearch(SdpOutcome.OutOfSteps, RoundingWorkSpent, null, iterations, checks, work) { ExactWork = meter.Used };
        }

        return new RoundingSearch(first.Outcome, first.Reason, null, iterations, checks, work) { ExactWork = meter.Used };
    }

    private sealed record Attempt(SdpOutcome Outcome, string Reason, ExactSdpSolution? Found, IReadOnlyList<double[][]>? Closest, bool Contradicts, int Iterations, int Checks, long Work);

    private static Attempt Try(SdpProblem problem, SdpLimits limits, ExactMeter meter)
    {
        Projector? projector = null;
        int checks = 0;
        ExactSdpSolution? found = null;
        bool exhausted = false;
        SdpNumericResult numeric = Sdp.Solve(problem, limits, Observe);
        if (found is not null)
        {
            return new Attempt(SdpOutcome.Found, "found", found, null, false, numeric.Iterations, checks, numeric.Work);
        }

        if (projector is { Consistent: false })
        {
            return new Attempt(SdpOutcome.NotRepresentable, Contradiction, null, null, true, numeric.Iterations, checks, numeric.Work);
        }

        IReadOnlyList<double[][]>? closest = numeric.Outcome == SdpOutcome.Converged ? numeric.X : null;
        string reason = numeric.Outcome switch
        {
            SdpOutcome.TooLarge => $"too many square terms for the algebra solver: {problem.LargestSide} (most {limits.MaxSide})",
            SdpOutcome.Infeasible => "the numeric search points to no sum of squares of this shape",
            SdpOutcome.Breakdown => "the numeric search lost precision",
            SdpOutcome.OutOfSteps => "the algebra solver ran out of steps",
            _ when meter.Spent => RoundingWorkSpent,
            _ when exhausted => "the algebra solver ran out of steps (rounding attempts)",
            _ => "no exact sum of squares was found near the numeric answer",
        };
        SdpOutcome outcome = numeric.Outcome == SdpOutcome.Converged ? SdpOutcome.NoExactSolution : numeric.Outcome;
        return new Attempt(outcome, reason, null, closest, false, numeric.Iterations, checks, numeric.Work);

        bool Observe(SdpIterate iterate)
        {
            if (!(iterate.PrimalResidual <= ResidualForRounding))
            {
                return false;
            }

            if (meter.Spent)
            {
                return true;
            }

            projector ??= new Projector(problem, meter);
            if (!projector.Consistent || meter.Spent)
            {
                return true;
            }

            foreach (BigInteger denominator in Denominators)
            {
                if (checks >= limits.MaxExactChecks)
                {
                    exhausted = true;
                    return false;
                }

                checks++;
                ExactSdpSolution? solution = TryExact(projector, problem, iterate.X, denominator, iterate.Iteration, meter);
                if (solution is not null)
                {
                    found = solution;
                    return true;
                }

                if (meter.Spent)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class ExactMeter(long limit)
    {
        public long Used { get; private set; }

        public bool Spent => Used > limit;

        public static ExactMeter Unlimited() => new(long.MaxValue);

        public void Charge(long units) => Used += Math.Max(0, units);
    }

    private static ExactSdpSolution? TryExact(Projector projector, SdpProblem problem, IReadOnlyList<double[][]> x, BigInteger denominator, int iteration, ExactMeter meter)
    {
        ArgumentNullException.ThrowIfNull(x);
        if (x.Count != problem.BlockSizes.Count)
        {
            throw new ArgumentException($"Expected {problem.BlockSizes.Count} blocks, got {x.Count}.", nameof(x));
        }

        var rounded = new List<IReadOnlyList<IReadOnlyList<Rational>>>(x.Count);
        for (int b = 0; b < x.Count; b++)
        {
            int n = problem.BlockSizes[b];
            var block = new Rational[n][];
            for (int i = 0; i < n; i++)
            {
                block[i] = new Rational[n];
            }

            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    double value = 0.5 * (x[b][i][j] + x[b][j][i]);
                    if (!double.IsFinite(value))
                    {
                        return null;
                    }

                    Rational r = Nearest(value, denominator);
                    block[i][j] = r;
                    block[j][i] = r;
                }
            }

            meter.Charge((long)n * n);
            rounded.Add(block);
        }

        IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>>? projected = projector.Apply(rounded);
        if (projected is null || meter.Spent)
        {
            return null;
        }

        var factors = new List<LdlResult>(projected.Count);
        foreach (IReadOnlyList<IReadOnlyList<Rational>> block in projected)
        {
            meter.Charge((long)block.Count * block.Count * block.Count / 3);
            LdlResult factor = Ldl.Decompose(block);
            if (factor.Kind == Definiteness.Indefinite)
            {
                return null;
            }

            factors.Add(factor);
        }

        return new ExactSdpSolution(projected, factors, denominator, iteration);
    }

    private sealed class Projector
    {
        private readonly SdpProblem problem;
        private readonly Rational[]? diagonal;
        private readonly Rational[][]? transform;
        private readonly int[]? pivotColumn;
        private readonly int rank;
        private readonly ExactMeter meter;

        internal Projector(SdpProblem problem, ExactMeter meter)
        {
            this.problem = problem;
            this.meter = meter;
            int m = problem.Constraints.Count;
            var owner = new Dictionary<(int, int, int), List<(int Constraint, Rational Value)>>();
            for (int k = 0; k < m; k++)
            {
                foreach (SdpEntry entry in problem.Constraints[k].Entries)
                {
                    var key = (entry.Block, entry.Row, entry.Column);
                    if (!owner.TryGetValue(key, out List<(int, Rational)>? list))
                    {
                        list = [];
                        owner[key] = list;
                    }

                    list.Add((k, entry.Value));
                }
            }

            var gram = new Rational[m][];
            for (int k = 0; k < m; k++)
            {
                gram[k] = new Rational[m];
                Array.Fill(gram[k], Rational.Zero);
            }

            bool isDiagonal = true;
            for (int k = 0; k < m; k++)
            {
                foreach (SdpEntry entry in problem.Constraints[k].Entries)
                {
                    Rational weight = entry.Row == entry.Column ? Rational.One : Rational.FromInteger(2);
                    List<(int, Rational)> sharing = owner[(entry.Block, entry.Row, entry.Column)];
                    meter.Charge(sharing.Count);
                    foreach ((int l, Rational value) in sharing)
                    {
                        gram[k][l] += weight * entry.Value * value;
                        if (l != k)
                        {
                            isDiagonal = false;
                        }
                    }
                }
            }

            Consistent = true;
            if (isDiagonal)
            {
                diagonal = new Rational[m];
                for (int k = 0; k < m; k++)
                {
                    diagonal[k] = gram[k][k];
                    if (diagonal[k].IsZero && !problem.Constraints[k].RightSide.IsZero)
                    {
                        Consistent = false;
                    }
                }

                return;
            }

            transform = new Rational[m][];
            for (int k = 0; k < m; k++)
            {
                transform[k] = new Rational[m];
                Array.Fill(transform[k], Rational.Zero);
                transform[k][k] = Rational.One;
            }

            pivotColumn = new int[m];
            int row = 0;
            for (int column = 0; column < m && row < m; column++)
            {
                if (meter.Spent)
                {
                    Unfinished = true;
                    break;
                }

                int pivot = -1;
                for (int r = row; r < m; r++)
                {
                    if (!gram[r][column].IsZero)
                    {
                        pivot = r;
                        break;
                    }
                }

                if (pivot < 0)
                {
                    continue;
                }

                (gram[row], gram[pivot]) = (gram[pivot], gram[row]);
                (transform[row], transform[pivot]) = (transform[pivot], transform[row]);
                Rational inverse = gram[row][column].Inverse();
                ScaleRow(gram[row], inverse);
                ScaleRow(transform[row], inverse);
                for (int r = 0; r < m; r++)
                {
                    if (r == row || gram[r][column].IsZero)
                    {
                        continue;
                    }

                    Rational factor = gram[r][column];
                    meter.Charge(2L * m);
                    SubtractRow(gram[r], gram[row], factor);
                    SubtractRow(transform[r], transform[row], factor);
                }

                pivotColumn[row] = column;
                row++;
            }

            rank = row;
        }

        internal bool Consistent { get; }

        private bool Unfinished { get; }

        internal IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>>? Apply(IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> blocks)
        {
            if (!Consistent || Unfinished || blocks.Count != problem.BlockSizes.Count)
            {
                return null;
            }

            int m = problem.Constraints.Count;
            meter.Charge(((long)m * m) + (2L * problem.Constraints.Sum(static c => (long)c.Entries.Count)));
            var residual = new Rational[m];
            for (int k = 0; k < m; k++)
            {
                residual[k] = problem.Constraints[k].RightSide - Measure(k, blocks);
            }

            Rational[] lambda = Solve(residual) ?? [];
            if (lambda.Length != m)
            {
                return null;
            }

            var result = new Rational[blocks.Count][][];
            for (int b = 0; b < blocks.Count; b++)
            {
                int n = problem.BlockSizes[b];
                result[b] = new Rational[n][];
                for (int i = 0; i < n; i++)
                {
                    result[b][i] = new Rational[n];
                    for (int j = 0; j < n; j++)
                    {
                        result[b][i][j] = blocks[b][i][j];
                    }
                }
            }

            for (int k = 0; k < m; k++)
            {
                if (lambda[k].IsZero)
                {
                    continue;
                }

                foreach (SdpEntry entry in problem.Constraints[k].Entries)
                {
                    Rational change = lambda[k] * entry.Value;
                    Rational[][] block = result[entry.Block];
                    block[entry.Row][entry.Column] += change;
                    if (entry.Row != entry.Column)
                    {
                        block[entry.Column][entry.Row] += change;
                    }
                }
            }

            IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> frozen =
                [.. result.Select(static b => (IReadOnlyList<IReadOnlyList<Rational>>)[.. b.Select(static r => (IReadOnlyList<Rational>)r)])];
            for (int k = 0; k < m; k++)
            {
                if (Measure(k, frozen) != problem.Constraints[k].RightSide)
                {
                    return null;
                }
            }

            return frozen;
        }

        private Rational Measure(int k, IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> blocks)
        {
            Rational sum = Rational.Zero;
            foreach (SdpEntry entry in problem.Constraints[k].Entries)
            {
                Rational value = entry.Value * blocks[entry.Block][entry.Row][entry.Column];
                sum += entry.Row == entry.Column ? value : value + (entry.Value * blocks[entry.Block][entry.Column][entry.Row]);
            }

            return sum;
        }

        private Rational[]? Solve(Rational[] residual)
        {
            int m = residual.Length;
            var lambda = new Rational[m];
            Array.Fill(lambda, Rational.Zero);
            if (diagonal is not null)
            {
                for (int k = 0; k < m; k++)
                {
                    if (diagonal[k].IsZero)
                    {
                        if (!residual[k].IsZero)
                        {
                            return null;
                        }

                        continue;
                    }

                    lambda[k] = residual[k] / diagonal[k];
                }

                return lambda;
            }

            if (transform is null || pivotColumn is null)
            {
                return null;
            }

            for (int r = 0; r < m; r++)
            {
                Rational value = Rational.Zero;
                for (int c = 0; c < m; c++)
                {
                    if (!transform[r][c].IsZero && !residual[c].IsZero)
                    {
                        value += transform[r][c] * residual[c];
                    }
                }

                if (r >= rank)
                {
                    if (!value.IsZero)
                    {
                        return null;
                    }
                }
                else
                {
                    lambda[pivotColumn[r]] = value;
                }
            }

            return lambda;
        }

        private static void ScaleRow(Rational[] row, Rational factor)
        {
            for (int i = 0; i < row.Length; i++)
            {
                if (!row[i].IsZero)
                {
                    row[i] *= factor;
                }
            }
        }

        private static void SubtractRow(Rational[] target, Rational[] source, Rational factor)
        {
            for (int i = 0; i < target.Length; i++)
            {
                if (!source[i].IsZero)
                {
                    target[i] -= factor * source[i];
                }
            }
        }
    }
}
