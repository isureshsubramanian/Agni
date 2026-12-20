using System.Numerics;

namespace Agni.Algebra;

public sealed record SdpEntry(int Block, int Row, int Column, Rational Value);

public sealed record SdpConstraint(IReadOnlyList<SdpEntry> Entries, Rational RightSide);

public sealed class SdpProblem
{
    public SdpProblem(IReadOnlyList<int> blockSizes, IReadOnlyList<SdpConstraint> constraints)
    {
        ArgumentNullException.ThrowIfNull(blockSizes);
        ArgumentNullException.ThrowIfNull(constraints);
        foreach (int size in blockSizes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size, nameof(blockSizes));
        }

        var normalised = new List<SdpConstraint>(constraints.Count);
        for (int k = 0; k < constraints.Count; k++)
        {
            SdpConstraint constraint = constraints[k] ?? throw new ArgumentException($"Constraint {k} is missing.", nameof(constraints));
            ArgumentNullException.ThrowIfNull(constraint.RightSide);
            var seen = new HashSet<(int, int, int)>();
            var entries = new List<SdpEntry>(constraint.Entries.Count);
            foreach (SdpEntry entry in constraint.Entries)
            {
                ArgumentNullException.ThrowIfNull(entry);
                ArgumentNullException.ThrowIfNull(entry.Value);
                if (entry.Block < 0 || entry.Block >= blockSizes.Count)
                {
                    throw new ArgumentException($"Constraint {k} names block {entry.Block}, but there are {blockSizes.Count} blocks.", nameof(constraints));
                }

                int size = blockSizes[entry.Block];
                if (entry.Row < 0 || entry.Column < 0 || entry.Row >= size || entry.Column >= size)
                {
                    throw new ArgumentException($"Constraint {k} names entry ({entry.Row}, {entry.Column}) outside block {entry.Block} of side {size}.", nameof(constraints));
                }

                int row = Math.Min(entry.Row, entry.Column);
                int column = Math.Max(entry.Row, entry.Column);
                if (!seen.Add((entry.Block, row, column)))
                {
                    throw new ArgumentException($"Constraint {k} names entry ({row}, {column}) of block {entry.Block} twice.", nameof(constraints));
                }

                if (!entry.Value.IsZero)
                {
                    entries.Add(new SdpEntry(entry.Block, row, column, entry.Value));
                }
            }

            normalised.Add(new SdpConstraint(entries, constraint.RightSide));
        }

        BlockSizes = [.. blockSizes];
        Constraints = normalised;
    }

    public IReadOnlyList<int> BlockSizes { get; }

    public IReadOnlyList<SdpConstraint> Constraints { get; }

    public int LargestSide => BlockSizes.Count == 0 ? 0 : BlockSizes.Max();
}

public sealed record SdpLimits(int MaxIterations, int MaxSide, int MaxExactChecks, long MaxWork)
{
    public static SdpLimits Default { get; } = new(120, 120, 240, 20_000_000_000);

    public long MaxExactWork { get; init; } = 4_000_000;

    public int SmallerBasisRetries { get; init; } = 3;
}

public enum SdpOutcome
{
    Found,
    NotRepresentable,
    TooLarge,
    Infeasible,
    Converged,
    OutOfSteps,
    Breakdown,
    NoExactSolution,
}

public sealed record SdpIterate(int Iteration, IReadOnlyList<double[][]> X, double PrimalResidual, double Mu);

public sealed record SdpNumericResult(SdpOutcome Outcome, int Iterations, long Work, IReadOnlyList<double[][]> X, double PrimalResidual, double Mu);

public static class Sdp
{
    private const double StepFraction = 0.95;
    private const int BisectionSteps = 30;
    private const double Tolerance = 1e-9;
    private const double InfeasibleDualObjective = 1e8;
    private const int RefinementRounds = 2;
    private const int StallIterations = 15;
    private const double StallShare = 0.5;
    private static readonly double[] SchurShifts = [1e-14, 1e-12, 1e-10];

    public static SdpNumericResult Solve(SdpProblem problem, SdpLimits limits, Func<SdpIterate, bool>? observer)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(limits);
        var state = new Solver(problem);
        return state.Run(limits, observer);
    }

    internal static double ToDouble(Rational value)
    {
        double numerator = (double)value.Numerator;
        double denominator = (double)value.Denominator;
        double result = numerator / denominator;
        if (double.IsFinite(numerator) && double.IsFinite(denominator) && double.IsFinite(result))
        {
            return result;
        }

        int shift = (int)Math.Max(0, Math.Max(value.Numerator.GetBitLength(), value.Denominator.GetBitLength()) - 1000);
        return (double)(value.Numerator >> shift) / (double)(value.Denominator >> shift);
    }

    internal static bool Cholesky(double[][] a, double[][] lower)
    {
        int n = a.Length;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = a[i][j];
                for (int k = 0; k < j; k++)
                {
                    sum -= lower[i][k] * lower[j][k];
                }

                if (i == j)
                {
                    if (!(sum > 0) || !double.IsFinite(sum))
                    {
                        return false;
                    }

                    lower[i][i] = Math.Sqrt(sum);
                }
                else
                {
                    lower[i][j] = sum / lower[j][j];
                }
            }

            for (int j = i + 1; j < n; j++)
            {
                lower[i][j] = 0;
            }
        }

        return true;
    }

    internal static double[][] NewMatrix(int n)
    {
        var result = new double[n][];
        for (int i = 0; i < n; i++)
        {
            result[i] = new double[n];
        }

        return result;
    }

    private sealed class Solver
    {
        private readonly int blocks;
        private readonly int[] sizes;
        private readonly int count;
        private readonly double[] rightSide;
        private readonly double scale;
        private readonly int[][][] rows;
        private readonly int[][][] columns;
        private readonly double[][][] values;
        private readonly int totalSide;
        private long work;
        private double[][]? schurMatrix;

        internal Solver(SdpProblem problem)
        {
            blocks = problem.BlockSizes.Count;
            sizes = [.. problem.BlockSizes];
            count = problem.Constraints.Count;
            totalSide = 0;
            foreach (int size in sizes)
            {
                totalSide += size;
            }

            double largest = 0;
            rightSide = new double[count];
            for (int k = 0; k < count; k++)
            {
                rightSide[k] = ToDouble(problem.Constraints[k].RightSide);
                double magnitude = rightSide[k] < 0 ? -rightSide[k] : rightSide[k];
                if (magnitude > largest)
                {
                    largest = magnitude;
                }
            }

            scale = largest > 0 ? largest : 1;
            for (int k = 0; k < count; k++)
            {
                rightSide[k] /= scale;
            }

            rows = new int[count][][];
            columns = new int[count][][];
            values = new double[count][][];
            for (int k = 0; k < count; k++)
            {
                var r = new List<int>[blocks];
                var c = new List<int>[blocks];
                var v = new List<double>[blocks];
                for (int b = 0; b < blocks; b++)
                {
                    r[b] = [];
                    c[b] = [];
                    v[b] = [];
                }

                foreach (SdpEntry entry in problem.Constraints[k].Entries)
                {
                    double value = ToDouble(entry.Value);
                    r[entry.Block].Add(entry.Row);
                    c[entry.Block].Add(entry.Column);
                    v[entry.Block].Add(value);
                    if (entry.Row != entry.Column)
                    {
                        r[entry.Block].Add(entry.Column);
                        c[entry.Block].Add(entry.Row);
                        v[entry.Block].Add(value);
                    }
                }

                rows[k] = new int[blocks][];
                columns[k] = new int[blocks][];
                values[k] = new double[blocks][];
                for (int b = 0; b < blocks; b++)
                {
                    rows[k][b] = [.. r[b]];
                    columns[k][b] = [.. c[b]];
                    values[k][b] = [.. v[b]];
                }
            }
        }

        internal SdpNumericResult Run(SdpLimits limits, Func<SdpIterate, bool>? observer)
        {
            double[][][] x = Identity(Math.Max(10.0, Math.Sqrt(totalSide)));
            double[][][] z = Identity(1.0);
            double[] y = new double[count];
            double residual = double.PositiveInfinity;
            double mu = double.PositiveInfinity;
            double stalledAt = double.PositiveInfinity;
            int stalledSince = 0;
            if (Largest() > limits.MaxSide)
            {
                return Result(SdpOutcome.TooLarge, 0, x, residual, mu);
            }

            for (int iteration = 0; ; iteration++)
            {
                double[] primal = PrimalResidual(x);
                double[][][] dualResidual = DualResidual(z, y);
                residual = MaxAbs(primal);
                mu = Inner(x, z) / totalSide;
                if (observer is not null && observer(new SdpIterate(iteration, Scaled(x), residual, mu)))
                {
                    return Result(SdpOutcome.Found, iteration, x, residual, mu);
                }

                if (residual < Tolerance && mu < Tolerance)
                {
                    return Result(SdpOutcome.Converged, iteration, x, residual, mu);
                }

                if (Dot(rightSide, y) > InfeasibleDualObjective)
                {
                    return Result(SdpOutcome.Infeasible, iteration, x, residual, mu);
                }

                if (residual >= Tolerance)
                {
                    if (residual < StallShare * stalledAt)
                    {
                        stalledAt = residual;
                        stalledSince = iteration;
                    }
                    else if (iteration - stalledSince >= StallIterations)
                    {
                        return Result(SdpOutcome.Breakdown, iteration, x, residual, mu);
                    }
                }

                if (iteration >= limits.MaxIterations || work > limits.MaxWork)
                {
                    return Result(SdpOutcome.OutOfSteps, iteration, x, residual, mu);
                }

                double[][][]? inverse = Inverse(z);
                if (inverse is null)
                {
                    return Result(SdpOutcome.Breakdown, iteration, x, residual, mu);
                }

                double[][]? schur = SchurFactor(x, inverse);
                if (schur is null)
                {
                    return Result(SdpOutcome.Breakdown, iteration, x, residual, mu);
                }

                double[][][] target = Combine(x, -1.0, null, 0.0);
                (double[][][] dxA, _, double[][][] dzA) = Direction(x, inverse, schur, primal, dualResidual, target);
                double alphaP = MaxStep(x, dxA);
                double alphaD = MaxStep(z, dzA);
                double muAffine = Inner(Combine(x, 1.0, dxA, alphaP), Combine(z, 1.0, dzA, alphaD)) / totalSide;
                double ratio = mu > 0 ? muAffine / mu : 0;
                ratio = ratio < 0 ? 0 : ratio > 1 ? 1 : ratio;
                double sigma = ratio * ratio * ratio;
                double[][][] corrector = new double[blocks][][];
                for (int b = 0; b < blocks; b++)
                {
                    double[][] product = Multiply(Multiply(dxA[b], dzA[b]), inverse[b]);
                    int n = sizes[b];
                    double[][] t = NewMatrix(n);
                    for (int i = 0; i < n; i++)
                    {
                        for (int j = 0; j < n; j++)
                        {
                            t[i][j] = (sigma * mu * inverse[b][i][j]) - x[b][i][j] - (0.5 * (product[i][j] + product[j][i]));
                        }
                    }

                    corrector[b] = t;
                }

                (double[][][] dx, double[] dy, double[][][] dz) = Direction(x, inverse, schur, primal, dualResidual, corrector);
                double stepP = MaxStep(x, dx);
                double stepD = MaxStep(z, dz);
                x = Combine(x, 1.0, dx, stepP);
                z = Combine(z, 1.0, dz, stepD);
                for (int k = 0; k < count; k++)
                {
                    y[k] += stepD * dy[k];
                }
            }
        }

        private int Largest()
        {
            int largest = 0;
            foreach (int size in sizes)
            {
                largest = Math.Max(largest, size);
            }

            return largest;
        }

        private SdpNumericResult Result(SdpOutcome outcome, int iteration, double[][][] x, double residual, double mu) =>
            new(outcome, iteration, work, Scaled(x), residual, mu);

        private double[][][] Scaled(double[][][] x)
        {
            var result = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                int n = sizes[b];
                result[b] = NewMatrix(n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        result[b][i][j] = x[b][i][j] * scale;
                    }
                }
            }

            return result;
        }

        private double[][][] Identity(double diagonal)
        {
            var result = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                result[b] = NewMatrix(sizes[b]);
                for (int i = 0; i < sizes[b]; i++)
                {
                    result[b][i][i] = diagonal;
                }
            }

            return result;
        }

        private double Apply(int k, double[][][] g)
        {
            double sum = 0;
            for (int b = 0; b < blocks; b++)
            {
                int[] r = rows[k][b];
                int[] c = columns[k][b];
                double[] v = values[k][b];
                for (int e = 0; e < r.Length; e++)
                {
                    sum += v[e] * g[b][r[e]][c[e]];
                }
            }

            return sum;
        }

        private double[] PrimalResidual(double[][][] x)
        {
            var result = new double[count];
            for (int k = 0; k < count; k++)
            {
                result[k] = rightSide[k] - Apply(k, x);
            }

            return result;
        }

        private double[][][] Adjoint(double[] y)
        {
            double[][][] result = Identity(0.0);
            for (int k = 0; k < count; k++)
            {
                for (int b = 0; b < blocks; b++)
                {
                    int[] r = rows[k][b];
                    int[] c = columns[k][b];
                    double[] v = values[k][b];
                    for (int e = 0; e < r.Length; e++)
                    {
                        result[b][r[e]][c[e]] += y[k] * v[e];
                    }
                }
            }

            return result;
        }

        private double[][][] DualResidual(double[][][] z, double[] y)
        {
            double[][][] adjoint = Adjoint(y);
            double[][][] result = Identity(1.0);
            for (int b = 0; b < blocks; b++)
            {
                for (int i = 0; i < sizes[b]; i++)
                {
                    for (int j = 0; j < sizes[b]; j++)
                    {
                        result[b][i][j] -= z[b][i][j] + adjoint[b][i][j];
                    }
                }
            }

            return result;
        }

        private double[][][]? Inverse(double[][][] z)
        {
            var result = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                int n = sizes[b];
                double[][] lower = NewMatrix(n);
                work += (long)n * n * n;
                if (!Cholesky(z[b], lower))
                {
                    return null;
                }

                double[][] inverseLower = NewMatrix(n);
                for (int j = 0; j < n; j++)
                {
                    inverseLower[j][j] = 1.0 / lower[j][j];
                    for (int i = j + 1; i < n; i++)
                    {
                        double sum = 0;
                        for (int k = j; k < i; k++)
                        {
                            sum -= lower[i][k] * inverseLower[k][j];
                        }

                        inverseLower[i][j] = sum / lower[i][i];
                    }
                }

                double[][] inverse = NewMatrix(n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j <= i; j++)
                    {
                        double sum = 0;
                        for (int k = i; k < n; k++)
                        {
                            sum += inverseLower[k][i] * inverseLower[k][j];
                        }

                        inverse[i][j] = sum;
                        inverse[j][i] = sum;
                    }
                }

                result[b] = inverse;
            }

            return result;
        }

        private double[][]? SchurFactor(double[][][] x, double[][][] inverse)
        {
            double[][] m = NewMatrix(count);
            for (int k = 0; k < count; k++)
            {
                for (int l = k; l < count; l++)
                {
                    double sum = 0;
                    for (int b = 0; b < blocks; b++)
                    {
                        int[] rk = rows[k][b];
                        int[] ck = columns[k][b];
                        double[] vk = values[k][b];
                        int[] rl = rows[l][b];
                        int[] cl = columns[l][b];
                        double[] vl = values[l][b];
                        double[][] xb = x[b];
                        double[][] wb = inverse[b];
                        work += (long)rk.Length * rl.Length;
                        for (int e = 0; e < rk.Length; e++)
                        {
                            double[] xRow = xb[ck[e]];
                            int i = rk[e];
                            double inner = 0;
                            for (int f = 0; f < rl.Length; f++)
                            {
                                inner += vl[f] * xRow[rl[f]] * wb[cl[f]][i];
                            }

                            sum += vk[e] * inner;
                        }
                    }

                    m[k][l] = sum;
                    m[l][k] = sum;
                }
            }

            double[][] lower = NewMatrix(count);
            work += (long)count * count * count / 3;
            if (Cholesky(m, lower))
            {
                schurMatrix = m;
                return lower;
            }

            double largest = 0;
            for (int k = 0; k < count; k++)
            {
                largest = Math.Max(largest, Math.Abs(m[k][k]));
            }

            foreach (double shift in SchurShifts)
            {
                double[][] shifted = NewMatrix(count);
                for (int k = 0; k < count; k++)
                {
                    Array.Copy(m[k], shifted[k], count);
                    shifted[k][k] += shift * largest;
                }

                work += (long)count * count * count / 3;
                if (Cholesky(shifted, lower))
                {
                    schurMatrix = m;
                    return lower;
                }
            }

            return null;
        }

        private double[] Refined(double[][] lower, double[] rhs)
        {
            double[] solution = SolveFactored(lower, rhs);
            if (schurMatrix is null)
            {
                return solution;
            }

            for (int round = 0; round < RefinementRounds; round++)
            {
                var rest = new double[count];
                for (int k = 0; k < count; k++)
                {
                    double sum = rhs[k];
                    double[] row = schurMatrix[k];
                    for (int l = 0; l < count; l++)
                    {
                        sum -= row[l] * solution[l];
                    }

                    rest[k] = sum;
                }

                work += (long)count * count;
                double[] correction = SolveFactored(lower, rest);
                for (int k = 0; k < count; k++)
                {
                    solution[k] += correction[k];
                }
            }

            return solution;
        }

        private (double[][][] Dx, double[] Dy, double[][][] Dz) Direction(double[][][] x, double[][][] inverse, double[][] schur, double[] primal, double[][][] dualResidual, double[][][] target)
        {
            var product = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                product[b] = Multiply(Multiply(x[b], dualResidual[b]), inverse[b]);
            }

            var rhs = new double[count];
            for (int k = 0; k < count; k++)
            {
                rhs[k] = primal[k] - Apply(k, target) + Apply(k, product);
            }

            double[] dy = Refined(schur, rhs);
            double[][][] adjoint = Adjoint(dy);
            var dz = new double[blocks][][];
            var dx = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                int n = sizes[b];
                dz[b] = NewMatrix(n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        dz[b][i][j] = dualResidual[b][i][j] - adjoint[b][i][j];
                    }
                }

                double[][] g = Multiply(Multiply(x[b], dz[b]), inverse[b]);
                dx[b] = NewMatrix(n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        dx[b][i][j] = target[b][i][j] - (0.5 * (g[i][j] + g[j][i]));
                    }
                }
            }

            return (dx, dy, dz);
        }

        private double[] SolveFactored(double[][] lower, double[] rhs)
        {
            int n = rhs.Length;
            var forward = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sum = rhs[i];
                for (int k = 0; k < i; k++)
                {
                    sum -= lower[i][k] * forward[k];
                }

                forward[i] = sum / lower[i][i];
            }

            var result = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double sum = forward[i];
                for (int k = i + 1; k < n; k++)
                {
                    sum -= lower[k][i] * result[k];
                }

                result[i] = sum / lower[i][i];
            }

            work += (long)n * n * 2;
            return result;
        }

        private double[][] Multiply(double[][] a, double[][] b)
        {
            int n = a.Length;
            double[][] result = NewMatrix(n);
            for (int i = 0; i < n; i++)
            {
                double[] row = result[i];
                for (int k = 0; k < n; k++)
                {
                    double factor = a[i][k];
                    if (factor == 0)
                    {
                        continue;
                    }

                    double[] other = b[k];
                    for (int j = 0; j < n; j++)
                    {
                        row[j] += factor * other[j];
                    }
                }
            }

            work += (long)n * n * n;
            return result;
        }

        private double[][][] Combine(double[][][] a, double factorA, double[][][]? d, double step)
        {
            var result = new double[blocks][][];
            for (int b = 0; b < blocks; b++)
            {
                int n = sizes[b];
                result[b] = NewMatrix(n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        double value = factorA * a[b][i][j];
                        if (d is not null)
                        {
                            value += step * d[b][i][j];
                        }

                        result[b][i][j] = value;
                    }
                }
            }

            return result;
        }

        private double MaxStep(double[][][] a, double[][][] d)
        {
            if (PositiveDefinite(a, d, 1.0 / StepFraction))
            {
                return 1.0;
            }

            double low = 0;
            double high = 1.0 / StepFraction;
            for (int s = 0; s < BisectionSteps; s++)
            {
                double middle = 0.5 * (low + high);
                if (PositiveDefinite(a, d, middle))
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return StepFraction * low;
        }

        private bool PositiveDefinite(double[][][] a, double[][][] d, double step)
        {
            double[][][] trial = Combine(a, 1.0, d, step);
            for (int b = 0; b < blocks; b++)
            {
                int n = sizes[b];
                work += (long)n * n * n / 3;
                if (!Cholesky(trial[b], NewMatrix(n)))
                {
                    return false;
                }
            }

            return true;
        }

        private double Inner(double[][][] a, double[][][] b)
        {
            double sum = 0;
            for (int block = 0; block < blocks; block++)
            {
                for (int i = 0; i < sizes[block]; i++)
                {
                    for (int j = 0; j < sizes[block]; j++)
                    {
                        sum += a[block][i][j] * b[block][i][j];
                    }
                }
            }

            return sum;
        }

        private static double MaxAbs(double[] values)
        {
            double largest = 0;
            foreach (double value in values)
            {
                double magnitude = value < 0 ? -value : value;
                if (magnitude > largest || double.IsNaN(magnitude))
                {
                    largest = magnitude;
                }
            }

            return largest;
        }

        private static double Dot(double[] a, double[] b)
        {
            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                sum += a[i] * b[i];
            }

            return sum;
        }
    }
}

public sealed record GramSetup(Poly Target, IReadOnlyList<Monomial> Basis, IReadOnlyList<Monomial> Products, SdpProblem Problem, IReadOnlyList<Monomial> Unreachable);

public sealed record SosResult(
    SdpOutcome Outcome,
    string Reason,
    IReadOnlyList<Monomial> Basis,
    IReadOnlyList<IReadOnlyList<Rational>>? Gram,
    IReadOnlyList<WeightedSquare> Squares,
    int Iterations,
    int ExactChecks,
    BigInteger Denominator)
{
    public bool HasCertificate => Outcome == SdpOutcome.Found;

    public Poly Expand()
    {
        Poly total = Poly.Zero;
        foreach (WeightedSquare square in Squares)
        {
            total += (square.Base * square.Base).Scale(square.Weight);
        }

        return total;
    }
}

public static class SumOfSquares
{
    public static GramSetup Setup(Poly target)
    {
        ArgumentNullException.ThrowIfNull(target);
        List<Monomial> basis = Prune(target, Candidates(target));
        var products = new List<Monomial>();
        var index = new Dictionary<Monomial, int>();
        var entries = new List<List<SdpEntry>>();
        for (int i = 0; i < basis.Count; i++)
        {
            for (int j = i; j < basis.Count; j++)
            {
                Monomial product = basis[i] * basis[j];
                if (!index.TryGetValue(product, out int k))
                {
                    k = products.Count;
                    index[product] = k;
                    products.Add(product);
                    entries.Add([]);
                }

                entries[k].Add(new SdpEntry(0, i, j, Rational.One));
            }
        }

        var unreachable = new List<Monomial>();
        foreach (Term term in target.Terms)
        {
            if (!index.ContainsKey(term.Monomial))
            {
                unreachable.Add(term.Monomial);
            }
        }

        var constraints = new List<SdpConstraint>(products.Count);
        for (int k = 0; k < products.Count; k++)
        {
            constraints.Add(new SdpConstraint(entries[k], target.CoefficientOf(products[k])));
        }

        var problem = new SdpProblem(basis.Count == 0 ? [] : [basis.Count], constraints);
        return new GramSetup(target, basis, products, problem, unreachable);
    }

    public static SosResult Find(Poly target, SdpLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        SdpLimits budget = limits ?? SdpLimits.Default;
        GramSetup setup = Setup(target);
        IReadOnlyList<Monomial> basis = setup.Basis;
        if (target.IsZero)
        {
            return new SosResult(SdpOutcome.Found, "the polynomial is 0", basis, null, [], 0, 0, BigInteger.One);
        }

        if (setup.Unreachable.Count > 0)
        {
            return new SosResult(SdpOutcome.NotRepresentable, $"no square of the allowed shape gives the term {setup.Unreachable[0]}", basis, null, [], 0, 0, BigInteger.Zero);
        }

        if (basis.Count > budget.MaxSide)
        {
            return new SosResult(SdpOutcome.TooLarge, $"too many square terms for the algebra solver: {basis.Count} (most {budget.MaxSide})", basis, null, [], 0, 0, BigInteger.Zero);
        }

        RoundingSearch search = Rounding.Search(setup.Problem, budget);
        if (search.Solution is null)
        {
            return new SosResult(search.Outcome, search.Reason, basis, null, [], search.Iterations, search.ExactChecks, BigInteger.Zero);
        }

        IReadOnlyList<IReadOnlyList<Rational>> gram = search.Solution.Blocks[0];
        LdlResult factor = search.Solution.Factors[0];
        var squares = new List<WeightedSquare>();
        for (int k = 0; k < basis.Count; k++)
        {
            if (factor.Diagonal[k].IsZero)
            {
                continue;
            }

            var terms = new List<Term>();
            for (int i = k; i < basis.Count; i++)
            {
                terms.Add(new Term(basis[i], factor.Lower[i][k]));
            }

            squares.Add(new WeightedSquare(factor.Diagonal[k], Poly.FromTerms(terms)));
        }

        var result = new SosResult(SdpOutcome.Found, "found", basis, gram, squares, search.Iterations, search.ExactChecks, search.Solution.Denominator);
        if (result.Expand() != target)
        {
            return result with { Outcome = SdpOutcome.NoExactSolution, Reason = "the rounded squares do not add up to the polynomial (solver fault)", Gram = null, Squares = [] };
        }

        return result;
    }

    private static List<Monomial> Candidates(Poly target)
    {
        int variables = target.VariableCount;
        if (target.IsZero)
        {
            return [];
        }

        var low = new int[variables];
        var high = new int[variables];
        Array.Fill(low, int.MaxValue);
        int lowDegree = int.MaxValue;
        int highDegree = 0;
        foreach (Term term in target.Terms)
        {
            for (int v = 0; v < variables; v++)
            {
                int e = term.Monomial.ExponentOf(v);
                low[v] = Math.Min(low[v], e);
                high[v] = Math.Max(high[v], e);
            }

            lowDegree = Math.Min(lowDegree, term.Monomial.Degree);
            highDegree = Math.Max(highDegree, term.Monomial.Degree);
        }

        for (int v = 0; v < variables; v++)
        {
            low[v] = (low[v] + 1) / 2;
            high[v] /= 2;
        }

        int degreeLow = (lowDegree + 1) / 2;
        int degreeHigh = highDegree / 2;
        var result = new List<Monomial>();
        var exponents = new int[variables];
        Enumerate(0, 0);
        result.Sort(Monomial.Grevlex);
        result.Reverse();
        return result;

        void Enumerate(int v, int degree)
        {
            if (degree > degreeHigh)
            {
                return;
            }

            if (v == variables)
            {
                if (degree >= degreeLow)
                {
                    result.Add(Monomial.FromExponents(exponents));
                }

                return;
            }

            for (int e = low[v]; e <= high[v]; e++)
            {
                exponents[v] = e;
                Enumerate(v + 1, degree + e);
            }

            exponents[v] = 0;
        }
    }

    private static List<Monomial> Prune(Poly target, List<Monomial> basis)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < basis.Count; i++)
            {
                Monomial square = basis[i] * basis[i];
                if (!target.CoefficientOf(square).IsZero)
                {
                    continue;
                }

                bool reachable = false;
                for (int a = 0; a < basis.Count && !reachable; a++)
                {
                    for (int b = a + 1; b < basis.Count; b++)
                    {
                        if (a != i && b != i && basis[a] * basis[b] == square)
                        {
                            reachable = true;
                            break;
                        }
                    }
                }

                if (!reachable)
                {
                    basis.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }

        return basis;
    }
}
