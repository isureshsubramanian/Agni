using System.Globalization;

namespace Agni.Algebra;

public enum Relation
{
    AtMost,
    Equal,
    AtLeast,
}

public enum LpStatus
{
    Optimal,
    Feasible,
    Infeasible,
    Unbounded,
    OutOfSteps,
    TooLarge,
    CheckFailed,
}

public sealed record LinearConstraint(IReadOnlyList<Rational> Coefficients, Relation Relation, Rational Bound);

public sealed record SimplexLimits(int MaxColumns, int MaxSteps)
{
    public static SimplexLimits Default { get; } = new(2000, 20000);
}

public sealed record LpResult(
    LpStatus Status,
    IReadOnlyList<Rational>? Point,
    Rational? Value,
    IReadOnlyList<Rational>? Multipliers,
    IReadOnlyList<Rational>? Ray,
    int Steps,
    string? Reason);

public sealed class LinearProgram
{
    public LinearProgram(
        int variableCount,
        IReadOnlyList<LinearConstraint> constraints,
        IReadOnlyList<Rational>? objective = null,
        IReadOnlyCollection<int>? freeVariables = null)
    {
        ArgumentNullException.ThrowIfNull(constraints);
        ArgumentOutOfRangeException.ThrowIfNegative(variableCount);
        for (int i = 0; i < constraints.Count; i++)
        {
            LinearConstraint row = constraints[i] ?? throw new ArgumentException($"Constraint {i} is missing.", nameof(constraints));
            if (row.Coefficients is null || row.Bound is null || row.Coefficients.Count != variableCount || row.Coefficients.Any(static c => c is null))
            {
                throw new ArgumentException($"Constraint {i} must have exactly {variableCount} coefficients and a bound.", nameof(constraints));
            }
        }

        if (objective is not null && (objective.Count != variableCount || objective.Any(static c => c is null)))
        {
            throw new ArgumentException($"The objective must have exactly {variableCount} coefficients.", nameof(objective));
        }

        var free = new bool[variableCount];
        foreach (int index in freeVariables ?? [])
        {
            if (index < 0 || index >= variableCount)
            {
                throw new ArgumentException($"Free variable {index} is not between 0 and {variableCount - 1}.", nameof(freeVariables));
            }

            free[index] = true;
        }

        VariableCount = variableCount;
        Constraints = [.. constraints];
        Objective = objective is null ? null : [.. objective];
        IsFree = free;
    }

    public int VariableCount { get; }

    public IReadOnlyList<LinearConstraint> Constraints { get; }

    public IReadOnlyList<Rational>? Objective { get; }

    public IReadOnlyList<bool> IsFree { get; }
}

public static class Simplex
{
    public static LpResult Solve(LinearProgram program, SimplexLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        limits ??= SimplexLimits.Default;
        if (program.VariableCount > limits.MaxColumns)
        {
            return new LpResult(
                LpStatus.TooLarge,
                null,
                null,
                null,
                null,
                0,
                "too many columns for the exact LP solver: " + program.VariableCount.ToString(CultureInfo.InvariantCulture) + " (most " + limits.MaxColumns.ToString(CultureInfo.InvariantCulture) + ")");
        }

        LpResult result = new Tableau(program, limits.MaxSteps).Run();
        string? fault = Check(program, result);
        return fault is null ? result : result with { Status = LpStatus.CheckFailed, Reason = "the exact LP answer did not re-check: " + fault };
    }

    public static string? Check(LinearProgram program, LpResult result)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(result);
        return result.Status switch
        {
            LpStatus.Feasible => program.Objective is not null ? "a program with an objective must end at an optimum, not only a feasible point" : CheckPoint(program, result.Point),
            LpStatus.Optimal => CheckOptimum(program, result),
            LpStatus.Infeasible => CheckFarkas(program, result.Multipliers),
            LpStatus.Unbounded => CheckRay(program, result),
            _ => null,
        };
    }

    private static string? CheckPoint(LinearProgram program, IReadOnlyList<Rational>? point)
    {
        if (point is null || point.Count != program.VariableCount || point.Any(static v => v is null))
        {
            return "the point does not have one value per variable";
        }

        for (int j = 0; j < program.VariableCount; j++)
        {
            if (!program.IsFree[j] && point[j].Sign < 0)
            {
                return $"variable {j} is {point[j]}, below 0";
            }
        }

        for (int i = 0; i < program.Constraints.Count; i++)
        {
            LinearConstraint row = program.Constraints[i];
            Rational left = Dot(row.Coefficients, point);
            int order = left.CompareTo(row.Bound);
            bool holds = row.Relation switch
            {
                Relation.AtMost => order <= 0,
                Relation.AtLeast => order >= 0,
                _ => order == 0,
            };
            if (!holds)
            {
                return $"constraint {i} gives {left}, which breaks its bound {row.Bound}";
            }
        }

        return null;
    }

    private static string? CheckMultiplierSigns(LinearProgram program, IReadOnlyList<Rational>? multipliers)
    {
        if (multipliers is null || multipliers.Count != program.Constraints.Count || multipliers.Any(static y => y is null))
        {
            return "the multipliers do not have one value per constraint";
        }

        for (int i = 0; i < multipliers.Count; i++)
        {
            Relation relation = program.Constraints[i].Relation;
            if ((relation == Relation.AtMost && multipliers[i].Sign < 0) || (relation == Relation.AtLeast && multipliers[i].Sign > 0))
            {
                return $"multiplier {i} is {multipliers[i]}, the wrong sign for its constraint";
            }
        }

        return null;
    }

    private static Rational Combined(LinearProgram program, IReadOnlyList<Rational> multipliers, int column)
    {
        Rational sum = Rational.Zero;
        for (int i = 0; i < multipliers.Count; i++)
        {
            if (!multipliers[i].IsZero)
            {
                sum += multipliers[i] * program.Constraints[i].Coefficients[column];
            }
        }

        return sum;
    }

    private static Rational CombinedBound(LinearProgram program, IReadOnlyList<Rational> multipliers)
    {
        Rational sum = Rational.Zero;
        for (int i = 0; i < multipliers.Count; i++)
        {
            sum += multipliers[i] * program.Constraints[i].Bound;
        }

        return sum;
    }

    private static string? CheckOptimum(LinearProgram program, LpResult result)
    {
        IReadOnlyList<Rational>? objective = program.Objective;
        if (objective is null)
        {
            return "a program without an objective has no optimum";
        }

        string? fault = CheckPoint(program, result.Point) ?? CheckMultiplierSigns(program, result.Multipliers);
        if (fault is not null)
        {
            return fault;
        }

        IReadOnlyList<Rational> point = result.Point!;
        IReadOnlyList<Rational> multipliers = result.Multipliers!;
        for (int j = 0; j < program.VariableCount; j++)
        {
            Rational reach = Combined(program, multipliers, j);
            int order = reach.CompareTo(objective[j]);
            if (program.IsFree[j] ? order != 0 : order < 0)
            {
                return $"the multipliers give {reach} for variable {j}, but the objective needs {(program.IsFree[j] ? "exactly" : "at least")} {objective[j]}";
            }
        }

        Rational value = Dot(objective, point);
        Rational bound = CombinedBound(program, multipliers);
        if (result.Value is null || result.Value != value || bound != value)
        {
            return $"the stated value {result.Value?.ToString() ?? "(none)"}, the point's value {value} and the multipliers' bound {bound} are not all equal";
        }

        return null;
    }

    private static string? CheckFarkas(LinearProgram program, IReadOnlyList<Rational>? multipliers)
    {
        string? fault = CheckMultiplierSigns(program, multipliers);
        if (fault is not null)
        {
            return fault;
        }

        for (int j = 0; j < program.VariableCount; j++)
        {
            Rational sum = Combined(program, multipliers!, j);
            if (program.IsFree[j] ? !sum.IsZero : sum.Sign < 0)
            {
                return $"the multipliers give {sum} for variable {j}, so the sum is not a contradiction";
            }
        }

        Rational bound = CombinedBound(program, multipliers!);
        return bound.Sign < 0 ? null : $"the multipliers give the bound {bound}, which is not below 0";
    }

    private static string? CheckRay(LinearProgram program, LpResult result)
    {
        IReadOnlyList<Rational>? objective = program.Objective;
        if (objective is null)
        {
            return "a program without an objective cannot be unbounded";
        }

        string? fault = CheckPoint(program, result.Point);
        if (fault is not null)
        {
            return fault;
        }

        IReadOnlyList<Rational>? ray = result.Ray;
        if (ray is null || ray.Count != program.VariableCount || ray.Any(static v => v is null))
        {
            return "the direction does not have one value per variable";
        }

        for (int j = 0; j < ray.Count; j++)
        {
            if (!program.IsFree[j] && ray[j].Sign < 0)
            {
                return $"the direction lowers variable {j} below 0";
            }
        }

        for (int i = 0; i < program.Constraints.Count; i++)
        {
            LinearConstraint row = program.Constraints[i];
            int sign = Dot(row.Coefficients, ray).Sign;
            bool holds = row.Relation switch
            {
                Relation.AtMost => sign <= 0,
                Relation.AtLeast => sign >= 0,
                _ => sign == 0,
            };
            if (!holds)
            {
                return $"moving along the direction breaks constraint {i}";
            }
        }

        Rational gain = Dot(objective, ray);
        return gain.Sign > 0 ? null : $"the direction changes the objective by {gain}, not upwards";
    }

    private static Rational Dot(IReadOnlyList<Rational> left, IReadOnlyList<Rational> right)
    {
        Rational sum = Rational.Zero;
        for (int j = 0; j < left.Count; j++)
        {
            if (!left[j].IsZero && !right[j].IsZero)
            {
                sum += left[j] * right[j];
            }
        }

        return sum;
    }

    private sealed class Tableau
    {
        private readonly LinearProgram program;
        private readonly int maxSteps;
        private readonly int rows;
        private readonly int columns;
        private readonly int[] plus;
        private readonly int[] minus;
        private readonly int[] rowSign;
        private readonly int[] identity;
        private readonly bool[] artificial;
        private readonly Rational[][] table;
        private readonly int[] basis;
        private int steps;

        public Tableau(LinearProgram program, int maxSteps)
        {
            this.program = program;
            this.maxSteps = maxSteps;
            rows = program.Constraints.Count;
            int n = program.VariableCount;
            plus = new int[n];
            minus = new int[n];
            int next = 0;
            for (int j = 0; j < n; j++)
            {
                plus[j] = next++;
                minus[j] = program.IsFree[j] ? next++ : -1;
            }

            rowSign = new int[rows];
            var relations = new Relation[rows];
            for (int i = 0; i < rows; i++)
            {
                LinearConstraint row = program.Constraints[i];
                rowSign[i] = row.Bound.Sign < 0 ? -1 : 1;
                relations[i] = rowSign[i] > 0 ? row.Relation : row.Relation switch
                {
                    Relation.AtMost => Relation.AtLeast,
                    Relation.AtLeast => Relation.AtMost,
                    _ => Relation.Equal,
                };
            }

            var slack = new int[rows];
            for (int i = 0; i < rows; i++)
            {
                slack[i] = relations[i] == Relation.Equal ? -1 : next++;
            }

            identity = new int[rows];
            for (int i = 0; i < rows; i++)
            {
                identity[i] = relations[i] == Relation.AtMost ? slack[i] : next++;
            }

            columns = next;
            artificial = new bool[columns];
            table = new Rational[rows][];
            basis = new int[rows];
            for (int i = 0; i < rows; i++)
            {
                LinearConstraint row = program.Constraints[i];
                Rational[] line = new Rational[columns + 1];
                Array.Fill(line, Rational.Zero);
                Rational sign = rowSign[i] > 0 ? Rational.One : Rational.MinusOne;
                for (int j = 0; j < n; j++)
                {
                    Rational a = row.Coefficients[j];
                    if (a.IsZero)
                    {
                        continue;
                    }

                    line[plus[j]] = a * sign;
                    if (minus[j] >= 0)
                    {
                        line[minus[j]] = -(a * sign);
                    }
                }

                if (relations[i] == Relation.AtLeast)
                {
                    line[slack[i]] = Rational.MinusOne;
                }

                line[identity[i]] = Rational.One;
                if (relations[i] != Relation.AtMost)
                {
                    artificial[identity[i]] = true;
                }

                line[columns] = row.Bound * sign;
                table[i] = line;
                basis[i] = identity[i];
            }
        }

        public LpResult Run()
        {
            if (artificial.Any(static a => a))
            {
                var phaseOneCost = new Rational[columns];
                for (int j = 0; j < columns; j++)
                {
                    phaseOneCost[j] = artificial[j] ? Rational.One : Rational.Zero;
                }

                Rational[] costRow = CostRow(phaseOneCost);
                int? outcome = Iterate(costRow, allowArtificial: true);
                if (outcome is null)
                {
                    return OutOfSteps();
                }

                if ((-costRow[columns]).Sign > 0)
                {
                    Rational[] dual = Dual(phaseOneCost);
                    var farkas = new Rational[rows];
                    for (int i = 0; i < rows; i++)
                    {
                        farkas[i] = rowSign[i] > 0 ? -dual[i] : dual[i];
                    }

                    return new LpResult(LpStatus.Infeasible, null, null, farkas, null, steps, "the constraints cannot all hold");
                }

                for (int r = 0; r < rows; r++)
                {
                    if (!artificial[basis[r]])
                    {
                        continue;
                    }

                    for (int j = 0; j < columns; j++)
                    {
                        if (!artificial[j] && !table[r][j].IsZero)
                        {
                            if (steps >= maxSteps)
                            {
                                return OutOfSteps();
                            }

                            Pivot(r, j, null);
                            break;
                        }
                    }
                }
            }

            IReadOnlyList<Rational>? objective = program.Objective;
            if (objective is null)
            {
                return new LpResult(LpStatus.Feasible, Point(), null, null, null, steps, null);
            }

            var cost = new Rational[columns];
            Array.Fill(cost, Rational.Zero);
            for (int j = 0; j < program.VariableCount; j++)
            {
                cost[plus[j]] = -objective[j];
                if (minus[j] >= 0)
                {
                    cost[minus[j]] = objective[j];
                }
            }

            Rational[] reduced = CostRow(cost);
            int? entering = Iterate(reduced, allowArtificial: false);
            if (entering is null)
            {
                return OutOfSteps();
            }

            IReadOnlyList<Rational> point = Point();
            if (entering.Value >= 0)
            {
                return new LpResult(LpStatus.Unbounded, point, null, null, Ray(entering.Value), steps, "the objective has no upper limit");
            }

            Rational[] minDual = Dual(cost);
            var multipliers = new Rational[rows];
            for (int i = 0; i < rows; i++)
            {
                multipliers[i] = rowSign[i] > 0 ? -minDual[i] : minDual[i];
            }

            return new LpResult(LpStatus.Optimal, point, Dot(objective, point), multipliers, null, steps, null);
        }

        private LpResult OutOfSteps() =>
            new(LpStatus.OutOfSteps, null, null, null, null, steps, "the exact LP solver ran out of steps (most " + maxSteps.ToString(CultureInfo.InvariantCulture) + " pivots)");

        private Rational[] CostRow(Rational[] cost)
        {
            var row = new Rational[columns + 1];
            for (int j = 0; j < columns; j++)
            {
                row[j] = cost[j];
            }

            row[columns] = Rational.Zero;
            for (int r = 0; r < rows; r++)
            {
                Rational c = cost[basis[r]];
                if (c.IsZero)
                {
                    continue;
                }

                for (int j = 0; j <= columns; j++)
                {
                    if (!table[r][j].IsZero)
                    {
                        row[j] -= c * table[r][j];
                    }
                }
            }

            return row;
        }

        private int? Iterate(Rational[] costRow, bool allowArtificial)
        {
            while (true)
            {
                int entering = -1;
                for (int j = 0; j < columns; j++)
                {
                    if ((allowArtificial || !artificial[j]) && costRow[j].Sign < 0)
                    {
                        entering = j;
                        break;
                    }
                }

                if (entering < 0)
                {
                    return -1;
                }

                int leaving = -1;
                Rational? best = null;
                for (int r = 0; r < rows; r++)
                {
                    Rational a = table[r][entering];
                    if (a.Sign <= 0)
                    {
                        continue;
                    }

                    Rational ratio = table[r][columns] / a;
                    int order = best is null ? -1 : ratio.CompareTo(best);
                    if (order < 0 || (order == 0 && basis[r] < basis[leaving]))
                    {
                        leaving = r;
                        best = ratio;
                    }
                }

                if (leaving < 0)
                {
                    return entering;
                }

                if (steps >= maxSteps)
                {
                    return null;
                }

                Pivot(leaving, entering, costRow);
            }
        }

        private void Pivot(int pivotRow, int column, Rational[]? costRow)
        {
            steps++;
            Rational[] line = table[pivotRow];
            Rational pivot = line[column];
            var nonZero = new List<int>();
            for (int j = 0; j <= columns; j++)
            {
                if (!line[j].IsZero)
                {
                    line[j] /= pivot;
                    nonZero.Add(j);
                }
            }

            for (int r = 0; r < rows; r++)
            {
                if (r != pivotRow)
                {
                    Eliminate(table[r], line, column, nonZero);
                }
            }

            if (costRow is not null)
            {
                Eliminate(costRow, line, column, nonZero);
            }

            basis[pivotRow] = column;
        }

        private static void Eliminate(Rational[] target, Rational[] line, int column, List<int> nonZero)
        {
            Rational factor = target[column];
            if (factor.IsZero)
            {
                return;
            }

            foreach (int j in nonZero)
            {
                target[j] -= factor * line[j];
            }
        }

        private Rational[] Dual(Rational[] cost)
        {
            var dual = new Rational[rows];
            for (int i = 0; i < rows; i++)
            {
                Rational sum = Rational.Zero;
                for (int r = 0; r < rows; r++)
                {
                    Rational c = cost[basis[r]];
                    if (!c.IsZero && !table[r][identity[i]].IsZero)
                    {
                        sum += c * table[r][identity[i]];
                    }
                }

                dual[i] = sum;
            }

            return dual;
        }

        private Rational[] StandardValues()
        {
            var values = new Rational[columns];
            Array.Fill(values, Rational.Zero);
            for (int r = 0; r < rows; r++)
            {
                values[basis[r]] = table[r][columns];
            }

            return values;
        }

        private Rational[] Original(Rational[] values)
        {
            var result = new Rational[program.VariableCount];
            for (int j = 0; j < result.Length; j++)
            {
                result[j] = minus[j] >= 0 ? values[plus[j]] - values[minus[j]] : values[plus[j]];
            }

            return result;
        }

        private Rational[] Point() => Original(StandardValues());

        private Rational[] Ray(int entering)
        {
            var values = new Rational[columns];
            Array.Fill(values, Rational.Zero);
            values[entering] = Rational.One;
            for (int r = 0; r < rows; r++)
            {
                values[basis[r]] = -table[r][entering];
            }

            return Original(values);
        }
    }
}
