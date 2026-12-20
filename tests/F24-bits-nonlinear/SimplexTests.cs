using Agni.Algebra;
using Agni.TestRunner;

namespace Agni.Tests.BitsNonLinear;

internal static class SimplexTests
{
    [Test]
    private static async Task Exact_simplex_finds_optima_and_contradictions_that_recheck(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string Variables, string Constraints, string? Objective, string Free, LpStatus Expected, string? Value, string? Point)[] rows =
        [
            ("textbook maximum", "x y", "x <= 4; 2*y <= 12; 3*x + 2*y <= 18", "3*x + 5*y", "", LpStatus.Optimal, "36", "2, 6"),
            ("fractional corner", "x y", "2*x + y <= 4; x + 3*y <= 5", "x + y", "", LpStatus.Optimal, "13/5", "7/5, 6/5"),
            ("equality and at-least rows need phase one", "x y", "x + y >= 2; x - y = 1", "-x - y", "", LpStatus.Optimal, "-2", "3/2, 1/2"),
            ("negative bound flips the row", "x y", "-x - y >= -3", "x", "", LpStatus.Optimal, "3", "3, 0"),
            ("free variable goes below zero", "x", "x >= -5", "-x", "x", LpStatus.Optimal, "5", "-5"),
            ("free variables in an equality system", "x y", "x + y = 1; x - y = 7", "0", "x y", LpStatus.Optimal, "0", "4, -3"),
            ("redundant equality keeps a stuck artificial", "x y", "x + y = 2; 2*x + 2*y = 4", "x", "", LpStatus.Optimal, "2", "2, 0"),
            ("Beale's example cycles without Bland's rule", "a b c d", "1/4*a - 8*b - c + 9*d <= 0; 1/2*a - 12*b - 1/2*c + 3*d <= 0; c <= 1", "3/4*a - 20*b + 1/2*c - 6*d", "", LpStatus.Optimal, "5/4", "1, 0, 1, 0"),
            ("feasibility without an objective", "x y", "x + y = 1; x - y >= 1/3", null, "", LpStatus.Feasible, null, null),
            ("no constraints and no objective", "x", "", null, "", LpStatus.Feasible, null, "0"),
            ("contradicting bounds", "x y", "x + y <= 1; x + y >= 2", "x", "", LpStatus.Infeasible, null, null),
            ("contradiction among free variables", "x y", "x - y = 1; y - x = 1", null, "x y", LpStatus.Infeasible, null, null),
            ("empty row with a negative bound", "x", "0*x >= 1", null, "", LpStatus.Infeasible, null, null),
            ("sign of variables alone contradicts", "x y", "x + y <= -1", "x", "", LpStatus.Infeasible, null, null),
            ("open upwards", "x y", "x - y <= 1", "x + y", "", LpStatus.Unbounded, null, null),
            ("free variable without limit", "x", "", "-x", "x", LpStatus.Unbounded, null, null),
        ];
        foreach ((string name, string variables, string constraints, string? objective, string free, LpStatus expected, string? value, string? point) in rows)
        {
            LinearProgram program = Build(variables, constraints, objective, free);
            LpResult result = Simplex.Solve(program);
            Check.Equal(expected, result.Status, name);
            Check.True(Simplex.Check(program, result) is null, name + " re-checks");
            if (value is not null)
            {
                Check.Equal(value, result.Value?.ToString(), name + " value");
            }

            if (point is not null)
            {
                Check.Equal(point, string.Join(", ", result.Point ?? []), name + " point");
            }

            LpResult again = Simplex.Solve(program);
            Check.True(
                again.Steps == result.Steps && Same(again.Point, result.Point) && Same(again.Multipliers, result.Multipliers) && Same(again.Ray, result.Ray),
                name + " gives the same answer every time");

            foreach ((string what, LpResult tampered) in Tamper(result))
            {
                Check.True(Simplex.Check(program, tampered) is not null, $"{name}: a {what} is refused");
            }
        }

        LinearProgram textbook = Build("x y", "x <= 4; 2*y <= 12; 3*x + 2*y <= 18", "3*x + 5*y", "");
        LpResult tight = Simplex.Solve(textbook, new SimplexLimits(2000, 1));
        Check.Equal(LpStatus.OutOfSteps, tight.Status, "one pivot is not enough");
        Check.Contains("ran out of steps", tight.Reason ?? "");
        LpResult wide = Simplex.Solve(textbook, new SimplexLimits(1, 20000));
        Check.Equal(LpStatus.TooLarge, wide.Status, "two columns above a limit of one");
        Check.Contains("too many columns for the exact LP solver: 2 (most 1)", wide.Reason ?? "");
        Check.Equal(2000, SimplexLimits.Default.MaxColumns, "plan limit of 2,000 columns");

        string[] names = ["x"];
        (string[] Hypotheses, bool Refutable)[] handelman =
        [
            (["x", "1 - x", "x^2 - x - 1"], true),
            (["x - 2", "3 - x", "-x^2 + 4*x - 4 - 1"], true),
            (["x", "x - 1"], false),
        ];
        foreach ((string[] hypotheses, bool refutable) in handelman)
        {
            string label = string.Join(", ", hypotheses) + " >= 0";
            List<Poly> products = [Poly.One];
            Poly[] facts = [.. hypotheses.Select(h => Poly.Parse(h, names))];
            for (int i = 0; i < facts.Length; i++)
            {
                products.Add(facts[i]);
                for (int k = i; k < facts.Length; k++)
                {
                    products.Add(facts[i] * facts[k]);
                }
            }

            List<Monomial> monomials = [.. products.SelectMany(static p => p.Terms.Select(static t => t.Monomial)).Distinct().Append(Monomial.One).Distinct()];
            var equations = new List<LinearConstraint>();
            foreach (Monomial m in monomials)
            {
                Rational target = m.IsOne ? Rational.MinusOne : Rational.Zero;
                equations.Add(new LinearConstraint([.. products.Select(p => p.CoefficientOf(m))], Relation.Equal, target));
            }

            LpResult answer = Simplex.Solve(new LinearProgram(products.Count, equations));
            Check.Equal(refutable ? LpStatus.Feasible : LpStatus.Infeasible, answer.Status, label);
            if (refutable)
            {
                Poly sum = Poly.Zero;
                for (int j = 0; j < products.Count; j++)
                {
                    sum += Poly.Constant(answer.Point![j]) * products[j];
                }

                Check.True(sum == Poly.Constant(Rational.MinusOne) && answer.Point!.All(static l => l.Sign >= 0), $"{label}: Σ λ·g = -1 with every λ >= 0");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static IEnumerable<(string What, LpResult Result)> Tamper(LpResult result)
    {
        if (result.Status is LpStatus.Optimal or LpStatus.Feasible && result.Point is { Count: > 0 } point)
        {
            yield return ("moved point", result with { Point = [.. point.Select(static (v, j) => j == 0 ? v - Rational.FromInteger(1000) : v)] });
        }

        if (result.Multipliers is { Count: > 0 } multipliers)
        {
            bool allZero = multipliers.All(static y => y.IsZero);
            yield return ("changed multiplier", result with { Multipliers = [.. multipliers.Select((v, i) => allZero ? (i == 0 ? Rational.One : v) : -v)] });
        }

        if (result.Value is { } value)
        {
            yield return ("wrong value", result with { Value = value + Rational.One });
        }

        if (result.Ray is { } ray)
        {
            yield return ("reversed direction", result with { Ray = [.. ray.Select(static v => -v)] });
        }

        if (result.Status == LpStatus.Infeasible)
        {
            yield return ("missing certificate", result with { Multipliers = null });
        }
    }

    private static bool Same(IReadOnlyList<Rational>? left, IReadOnlyList<Rational>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);

    private static LinearProgram Build(string variables, string constraints, string? objective, string free)
    {
        string[] names = variables.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = new List<LinearConstraint>();
        foreach (string text in constraints.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            (string symbol, Relation relation) = text.Contains("<=", StringComparison.Ordinal) ? ("<=", Relation.AtMost)
                : text.Contains(">=", StringComparison.Ordinal) ? (">=", Relation.AtLeast)
                : ("=", Relation.Equal);
            int at = text.IndexOf(symbol, StringComparison.Ordinal);
            Poly side = Poly.Parse(text[..at], names) - Poly.Parse(text[(at + symbol.Length)..], names);
            rows.Add(new LinearConstraint(Linear(side, names.Length), relation, -side.ConstantTerm));
        }

        Rational[]? goal = objective is null ? null : Linear(Poly.Parse(objective, names), names.Length);
        int[] freeIndexes = [.. free.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => Array.IndexOf(names, f))];
        return new LinearProgram(names.Length, rows, goal, freeIndexes);
    }

    private static Rational[] Linear(Poly poly, int count) => [.. Enumerable.Range(0, count).Select(i => poly.CoefficientOf(Monomial.Variable(i)))];
}
