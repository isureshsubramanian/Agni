namespace Agni.Algebra;

internal sealed class SmallerBasis
{
    private const double TinyDiagonal = 1e-300;

    private const double SmallestGap = 30;

    private const double SmallShare = 1e-2;

    private SmallerBasis(SdpProblem problem, IReadOnlyList<int> origin, IReadOnlyList<Rational[][]> maps)
    {
        Problem = problem;
        Origin = origin;
        Maps = maps;
    }

    public SdpProblem Problem { get; }

    public IReadOnlyList<int> Origin { get; }

    public IReadOnlyList<Rational[][]> Maps { get; }

    public static SmallerBasis Whole(SdpProblem problem)
    {
        var maps = new List<Rational[][]>();
        for (int b = 0; b < problem.BlockSizes.Count; b++)
        {
            maps.Add(Identity(problem.BlockSizes[b]));
        }

        return new SmallerBasis(problem, [.. Enumerable.Range(0, problem.BlockSizes.Count)], maps);
    }

    public SmallerBasis? Shrink(IReadOnlyList<double[][]> x, Action<long> charge)
    {
        int blocks = Problem.BlockSizes.Count;
        if (x.Count != blocks)
        {
            return null;
        }

        var all = new List<double>();
        for (int b = 0; b < blocks; b++)
        {
            for (int i = 0; i < Problem.BlockSizes[b]; i++)
            {
                if (!double.IsFinite(x[b][i][i]))
                {
                    return null;
                }

                all.Add(Math.Max(x[b][i][i], TinyDiagonal));
            }
        }

        double cut = Gap(all);
        if (!(cut > 0))
        {
            return null;
        }

        var kernels = new List<Rational[]>[blocks];
        for (int b = 0; b < blocks; b++)
        {
            int n = Problem.BlockSizes[b];
            kernels[b] = [];
            for (int i = 0; i < n; i++)
            {
                if (x[b][i][i] < cut)
                {
                    var unit = new Rational[n];
                    Array.Fill(unit, Rational.Zero);
                    unit[i] = Rational.One;
                    kernels[b].Add(unit);
                }
            }
        }

        return Apply(kernels, charge);
    }

    public SmallerBasis? Apply(IReadOnlyList<IReadOnlyList<Rational[]>> kernels, Action<long> charge)
    {
        int blocks = Problem.BlockSizes.Count;
        if (kernels.Count != blocks || kernels.All(static k => k.Count == 0))
        {
            return null;
        }

        var newSizes = new List<int>();
        var newOrigin = new List<int>();
        var newMaps = new List<Rational[][]>();
        var local = new Rational[blocks][][];
        var target = new int[blocks];
        for (int b = 0; b < blocks; b++)
        {
            int n = Problem.BlockSizes[b];
            Rational[][] range = Range(kernels[b], n);
            int r = range.Length == 0 ? 0 : range[0].Length;
            target[b] = r == 0 ? -1 : newSizes.Count;
            local[b] = range;
            if (r > 0)
            {
                newSizes.Add(r);
                newOrigin.Add(Origin[b]);
                newMaps.Add(Multiply(Maps[b], range));
            }
        }

        if (newSizes.Count == 0)
        {
            return null;
        }

        var nonZero = new List<(int Index, Rational Value)>[blocks][];
        for (int b = 0; b < blocks; b++)
        {
            nonZero[b] = [.. local[b].Select(static row => row.Select(static (v, p) => (p, v)).Where(static t => !t.v.IsZero).ToList())];
        }

        var constraints = new List<SdpConstraint>();
        foreach (SdpConstraint constraint in Problem.Constraints)
        {
            var sums = new SortedDictionary<(int Block, int Row, int Column), Rational>();
            foreach (SdpEntry entry in constraint.Entries)
            {
                int nb = target[entry.Block];
                if (nb < 0)
                {
                    continue;
                }

                List<(int Index, Rational Value)> left = nonZero[entry.Block][entry.Row];
                List<(int Index, Rational Value)> right = nonZero[entry.Block][entry.Column];
                charge((long)left.Count * right.Count);
                foreach ((int p, Rational a) in left)
                {
                    foreach ((int q, Rational c) in right)
                    {
                        if (entry.Row == entry.Column && q < p)
                        {
                            continue;
                        }

                        Rational add = entry.Value * a * c;
                        if (entry.Row != entry.Column && p == q)
                        {
                            add += add;
                        }

                        (int, int, int) key = (nb, Math.Min(p, q), Math.Max(p, q));
                        sums[key] = sums.TryGetValue(key, out Rational? known) ? known + add : add;
                    }
                }
            }

            List<SdpEntry> entries = [.. sums.Where(static e => !e.Value.IsZero).Select(static e => new SdpEntry(e.Key.Block, e.Key.Row, e.Key.Column, e.Value))];
            if (entries.Count == 0)
            {
                if (!constraint.RightSide.IsZero)
                {
                    return null;
                }

                continue;
            }

            constraints.Add(new SdpConstraint(entries, constraint.RightSide));
        }

        return new SmallerBasis(new SdpProblem(newSizes, constraints), newOrigin, newMaps);
    }

    public ExactSdpSolution Expand(IReadOnlyList<int> wholeSizes, ExactSdpSolution part)
    {
        var blocks = new Rational[wholeSizes.Count][][];
        for (int b = 0; b < blocks.Length; b++)
        {
            blocks[b] = Zeros(wholeSizes[b], wholeSizes[b]);
        }

        for (int b = 0; b < Origin.Count; b++)
        {
            Rational[][] map = Maps[b];
            int n = map.Length;
            int r = map[0].Length;
            IReadOnlyList<IReadOnlyList<Rational>> y = part.Blocks[b];
            var left = new Rational[n][];
            for (int i = 0; i < n; i++)
            {
                left[i] = new Rational[r];
                for (int q = 0; q < r; q++)
                {
                    Rational sum = Rational.Zero;
                    for (int p = 0; p < r; p++)
                    {
                        if (!map[i][p].IsZero && !y[p][q].IsZero)
                        {
                            sum += map[i][p] * y[p][q];
                        }
                    }

                    left[i][q] = sum;
                }
            }

            Rational[][] whole = blocks[Origin[b]];
            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    Rational sum = Rational.Zero;
                    for (int q = 0; q < r; q++)
                    {
                        if (!left[i][q].IsZero && !map[j][q].IsZero)
                        {
                            sum += left[i][q] * map[j][q];
                        }
                    }

                    whole[i][j] = sum;
                    whole[j][i] = sum;
                }
            }
        }

        IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>> frozen =
            [.. blocks.Select(static b => (IReadOnlyList<IReadOnlyList<Rational>>)[.. b.Select(static r => (IReadOnlyList<Rational>)r)])];
        LdlResult[] factors = [.. frozen.Select(Ldl.Decompose)];
        return new ExactSdpSolution(frozen, factors, part.Denominator, part.Iteration);
    }

    private static double Gap(List<double> values)
    {
        values.Sort();
        double largest = values[^1];
        double best = SmallestGap;
        double cut = 0;
        for (int i = 0; i + 1 < values.Count; i++)
        {
            if (values[i] > largest * SmallShare)
            {
                break;
            }

            double ratio = values[i + 1] / values[i];
            if (ratio >= best)
            {
                best = ratio;
                cut = values[i + 1];
            }
        }

        return cut;
    }

    private static Rational[][] Range(IReadOnlyList<Rational[]> kernel, int n)
    {
        var rows = new List<Rational[]>();
        var pivots = new List<int>();
        foreach (Rational[] vector in kernel)
        {
            var row = (Rational[])vector.Clone();
            for (int r = 0; r < rows.Count; r++)
            {
                Rational factor = row[pivots[r]];
                if (factor.IsZero)
                {
                    continue;
                }

                for (int c = 0; c < n; c++)
                {
                    if (!rows[r][c].IsZero)
                    {
                        row[c] -= factor * rows[r][c];
                    }
                }
            }

            int pivot = Array.FindIndex(row, static v => !v.IsZero);
            if (pivot < 0)
            {
                continue;
            }

            Rational inverse = row[pivot].Inverse();
            for (int c = 0; c < n; c++)
            {
                row[c] *= inverse;
            }

            for (int r = 0; r < rows.Count; r++)
            {
                Rational factor = rows[r][pivot];
                if (factor.IsZero)
                {
                    continue;
                }

                for (int c = 0; c < n; c++)
                {
                    if (!row[c].IsZero)
                    {
                        rows[r][c] -= factor * row[c];
                    }
                }
            }

            rows.Add(row);
            pivots.Add(pivot);
        }

        var isPivot = new bool[n];
        foreach (int pivot in pivots)
        {
            isPivot[pivot] = true;
        }

        int[] free = [.. Enumerable.Range(0, n).Where(c => !isPivot[c])];
        Rational[][] range = Zeros(n, free.Length);
        for (int f = 0; f < free.Length; f++)
        {
            range[free[f]][f] = Rational.One;
            for (int r = 0; r < rows.Count; r++)
            {
                range[pivots[r]][f] = -rows[r][free[f]];
            }
        }

        return range;
    }

    private static Rational[][] Identity(int n)
    {
        Rational[][] result = Zeros(n, n);
        for (int i = 0; i < n; i++)
        {
            result[i][i] = Rational.One;
        }

        return result;
    }

    private static Rational[][] Zeros(int rows, int columns)
    {
        var result = new Rational[rows][];
        for (int i = 0; i < rows; i++)
        {
            result[i] = new Rational[columns];
            Array.Fill(result[i], Rational.Zero);
        }

        return result;
    }

    private static Rational[][] Multiply(Rational[][] left, Rational[][] right)
    {
        int rows = left.Length;
        int inner = right.Length;
        int columns = inner == 0 ? 0 : right[0].Length;
        Rational[][] result = Zeros(rows, columns);
        for (int i = 0; i < rows; i++)
        {
            for (int k = 0; k < inner; k++)
            {
                if (left[i][k].IsZero)
                {
                    continue;
                }

                for (int j = 0; j < columns; j++)
                {
                    if (!right[k][j].IsZero)
                    {
                        result[i][j] += left[i][k] * right[k][j];
                    }
                }
            }
        }

        return result;
    }
}
