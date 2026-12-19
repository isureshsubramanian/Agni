using System.Numerics;

namespace Agni.Algebra;

public abstract record IntegerRefutation;

public sealed record IntegerLeaf(IReadOnlyList<Rational> Multipliers) : IntegerRefutation;

public sealed record IntegerSplit(int Column, BigInteger Floor, IntegerRefutation Lower, IntegerRefutation Upper) : IntegerRefutation;

public sealed record IntegerSearchResult(LpStatus Status, IntegerRefutation? Tree, long Work);

public static class BranchAndBound
{
    public static IntegerSearchResult Refute(
        int variableCount,
        IReadOnlyList<LinearConstraint> constraints,
        SimplexLimits limits,
        long workLimit,
        int depthLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(constraints);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentOutOfRangeException.ThrowIfNegative(variableCount);
        ArgumentOutOfRangeException.ThrowIfNegative(workLimit);
        ArgumentOutOfRangeException.ThrowIfNegative(depthLimit);
        cancellationToken.ThrowIfCancellationRequested();
        if (variableCount > limits.MaxColumns)
        {
            return new IntegerSearchResult(LpStatus.TooLarge, null, 0);
        }

        var search = new Search(variableCount, constraints, limits, workLimit, depthLimit, cancellationToken);
        IntegerRefutation? tree = search.Visit(0);
        return new IntegerSearchResult(tree is null ? search.Status : LpStatus.Infeasible, tree, search.Work);
    }

    private sealed class Search(
        int variableCount,
        IReadOnlyList<LinearConstraint> constraints,
        SimplexLimits limits,
        long workLimit,
        int depthLimit,
        CancellationToken cancellationToken)
    {
        private readonly List<LinearConstraint> rows = [.. constraints];
        private readonly int[] free = [.. Enumerable.Range(0, variableCount)];
        private int stepsLeft = limits.MaxSteps;

        public LpStatus Status { get; private set; }

        public long Work { get; private set; }

        public IntegerRefutation? Visit(int depth)
        {
            LpResult? result = Solve(null);
            if (result?.Status == LpStatus.Infeasible)
            {
                return new IntegerLeaf(result.Multipliers!);
            }

            if (result?.Status != LpStatus.Feasible || result.Point is not { } point)
            {
                return null;
            }

            int column = 0;
            while (column < point.Count && point[column].IsInteger)
            {
                column++;
            }

            if (column == point.Count)
            {
                return null;
            }

            if (depth >= depthLimit)
            {
                Status = LpStatus.OutOfSteps;
                return null;
            }

            BigInteger floor = point[column].Floor();
            Rational[] direction = new Rational[variableCount];
            Array.Fill(direction, Rational.Zero);
            direction[column] = Rational.MinusOne;
            LpResult? minimum = Solve(direction);
            if (minimum is null || minimum.Status is not (LpStatus.Optimal or LpStatus.Unbounded))
            {
                return null;
            }

            IntegerRefutation? lower;
            if (minimum.Value is { IsInteger: false } maximum && -maximum > Rational.FromInteger(floor))
            {
                lower = new IntegerLeaf([.. minimum.Multipliers!, Rational.One]);
            }
            else
            {
                direction[column] = Rational.One;
                rows.Add(new LinearConstraint(direction, Relation.AtMost, Rational.FromInteger(floor)));
                lower = Visit(depth + 1);
                rows.RemoveAt(rows.Count - 1);
                if (lower is null)
                {
                    return null;
                }

                direction[column] = Rational.MinusOne;
            }

            rows.Add(new LinearConstraint(direction, Relation.AtMost, Rational.FromInteger(-floor - 1)));
            IntegerRefutation? upper = Visit(depth + 1);
            rows.RemoveAt(rows.Count - 1);
            return upper is null ? null : new IntegerSplit(column, floor, lower, upper);
        }

        private LpResult? Solve(Rational[]? objective)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long cells = ((2L * variableCount) + (2L * rows.Count) + 1) * (rows.Count + 1L);
            long passes = (workLimit - Work) / cells;
            if (stepsLeft <= 0 || passes <= 0)
            {
                Status = LpStatus.OutOfSteps;
                return null;
            }

            int pivots = (int)Math.Min(stepsLeft - 1L, passes - 1);
            var program = new LinearProgram(variableCount, rows, objective, free);
            LpResult result = Simplex.Solve(program, limits with { MaxSteps = pivots });
            stepsLeft -= result.Steps + 1;
            Work += cells * (result.Steps + 1L);
            Status = result.Status;
            return result;
        }
    }
}
