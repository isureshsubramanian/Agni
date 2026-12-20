using System.Numerics;
using Agni.Algebra;
using Agni.TestRunner;

namespace Agni.Tests.BitsNonLinear;

internal static class SdpTests
{
    [Test]
    private static async Task Sum_of_squares_search_gives_exact_squares_or_honestly_none(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string Text, string Names, SdpOutcome Outcome, string Squares)[] rows =
        [
            ("A5 Parrilo", "2*x^4 + 2*x^3*y - x^2*y^2 + 5*y^4", "x y", SdpOutcome.Found, "2*(x^2 + 1/2*x*y - 1/2*y^2)^2 + 1/2*(x*y + y^2)^2 + 4*(y^2)^2"),
            ("A6 Cauchy gap", "(a^2 + b^2)*(c^2 + d^2) - (a*c + b*d)^2", "a b c d", SdpOutcome.Found, "1*(b*c - a*d)^2"),
            ("A8 mix times 4", "4*p^2 - 12*p*q + 12*q^2", "p q", SdpOutcome.Found, "4*(p - 3/2*q)^2 + 3*(q)^2"),
            ("A4 bowl", "5*a^2 + 2*a*b + 3*b^2 - 4*a + 6", "a b", SdpOutcome.Found, "5*(a + 1/5*b - 2/5)^2 + 14/5*(b + 1/7)^2 + 36/7*(1)^2"),
            ("quartic with constant", "x^4 - 3*x^2 + 3", "x", SdpOutcome.Found, "1*(x^2 - 5/3)^2 + 1/3*(x)^2 + 2/9*(1)^2"),
            ("square with zeros", "(x - y)^4", "x y", SdpOutcome.Found, "1*(x^2 - 2*x*y + y^2)^2"),
            ("Motzkin times x^2 + y^2 + 1", "(x^2 + y^2 + 1)*(x^4*y^2 + x^2*y^4 - 3*x^2*y^2 + 1)", "x y", SdpOutcome.Found, "1*(x^3*y + 1/2*x*y^3 - 3/2*x*y)^2 + 1*(x^2*y^2 - 1)^2 + 3/4*(x*y^3 - x*y)^2 + 1*(x^2*y - y)^2 + 1*(x*y^2 - x)^2"),
            ("Robinson times x^2 + y^2 + z^2", "(x^2 + y^2 + z^2)*(x^6 + y^6 + z^6 - x^4*y^2 - x^2*y^4 - x^4*z^2 - x^2*z^4 - y^4*z^2 - y^2*z^4 + 3*x^2*y^2*z^2)", "x y z", SdpOutcome.Found, ""),
            ("six unknowns, 84 square terms", "(a + b + c + d + e + f)^6 + a^6 + b^6 + c^6 + d^6 + e^6 + f^6 + 1", "a b c d e f", SdpOutcome.Found, ""),
            ("R14 Motzkin", "x^4*y^2 + x^2*y^4 - 3*x^2*y^2 + 1", "x y", SdpOutcome.Infeasible, "the numeric search points to no sum of squares of this shape"),
            ("Robinson", "x^6 + y^6 + z^6 - x^4*y^2 - x^2*y^4 - x^4*z^2 - x^2*z^4 - y^4*z^2 - y^2*z^4 + 3*x^2*y^2*z^2", "x y z", SdpOutcome.Infeasible, "the numeric search points to no sum of squares of this shape"),
            ("negative square", "-x^2", "x", SdpOutcome.Infeasible, "the numeric search points to no sum of squares of this shape"),
            ("odd degree", "x^3 + 1", "x", SdpOutcome.NotRepresentable, "no square of the allowed shape gives the term x0^3"),
        ];
        foreach ((string name, string text, string names, SdpOutcome outcome, string squares) in rows)
        {
            string[] variables = names.Split(' ');
            Poly target = Poly.Parse(text, variables);
            SosResult result = SumOfSquares.Find(target);
            Check.Equal(outcome, result.Outcome, name + " outcome");
            if (outcome != SdpOutcome.Found)
            {
                Check.Equal(squares, result.Reason, name + " reason");
                Check.True(result.Squares.Count == 0 && result.Gram is null, name + " has no certificate");
                continue;
            }

            Check.True(result.Expand() == target, name + ": the squares add up to the polynomial exactly");
            Check.True(result.Squares.All(static s => s.Weight.Sign > 0), name + ": every weight is positive");
            Check.True(result.Gram is not null && Ldl.Decompose(result.Gram).Kind != Definiteness.Indefinite, name + ": the Gram matrix is exactly positive semidefinite");
            string written = Write(result, variables);
            if (squares.Length > 0)
            {
                Check.Equal(squares, written, name + " certificate text");
                Check.Equal(written, Write(SumOfSquares.Find(target), variables), name + " is the same on a second run");
            }
        }

        Poly parrilo = Poly.Parse("2*x^4 + 2*x^3*y - x^2*y^2 + 5*y^4", ["x", "y"]);
        (string Name, SdpLimits Limits, SdpOutcome Outcome, string Reason)[] budgets =
        [
            ("no iterations", SdpLimits.Default with { MaxIterations = 0 }, SdpOutcome.OutOfSteps, "the algebra solver ran out of steps"),
            ("no work", SdpLimits.Default with { MaxWork = 0, MaxExactChecks = 0 }, SdpOutcome.OutOfSteps, "the algebra solver ran out of steps"),
            ("side 2", SdpLimits.Default with { MaxSide = 2 }, SdpOutcome.TooLarge, "too many square terms for the algebra solver: 3 (most 2)"),
        ];
        foreach ((string name, SdpLimits limits, SdpOutcome outcome, string reason) in budgets)
        {
            SosResult result = SumOfSquares.Find(parrilo, limits);
            Check.Equal(outcome, result.Outcome, name + " outcome");
            Check.Equal(reason, result.Reason, name + " reason");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    [Test]
    private static async Task Sdp_numbers_rounding_and_projection_are_exact(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (double Value, string Exact, long Denominator, string Nearest)[] numbers =
        [
            (0.5, "1/2", 3, "2/3"),
            (-2.0, "-2", 1, "-2"),
            (0.1, "3602879701896397/36028797018963968", 4, "0"),
            (1.0 / 3.0, "6004799503160661/18014398509481984", 6, "1/3"),
            (-0.75, "-3/4", 2, "-1/2"),
            (double.Epsilon, "1/" + BigInteger.Pow(2, 1074).ToString(System.Globalization.CultureInfo.InvariantCulture), 1, "0"),
            (1e20, "100000000000000000000", 7, "100000000000000000000"),
        ];
        foreach ((double value, string exact, long denominator, string nearest) in numbers)
        {
            string row = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            Check.Equal(exact, Rounding.FromDouble(value).ToString(), row + " as an exact fraction");
            Check.Equal(nearest, Rounding.Nearest(value, denominator).ToString(), $"{row} to the nearest 1/{denominator}");
        }

        (string Name, SdpConstraint[] Constraints, double[] Expected)[] known =
        [
            ("diagonal ones", [Constraint("1", (0, 0, "1")), Constraint("1", (1, 1, "1"))], [1, 0, 1]),
            ("off-diagonal one", [Constraint("2", (0, 1, "1"))], [1, 1, 1]),
        ];
        foreach ((string name, SdpConstraint[] constraints, double[] expected) in known)
        {
            SdpNumericResult numeric = Sdp.Solve(new SdpProblem([2], constraints), SdpLimits.Default, null);
            Check.Equal(SdpOutcome.Converged, numeric.Outcome, name + " converges");
            double[] got = [numeric.X[0][0][0], numeric.X[0][0][1], numeric.X[0][1][1]];
            for (int i = 0; i < 3; i++)
            {
                double gap = got[i] - expected[i];
                Check.True(gap < 1e-6 && gap > -1e-6, $"{name} entry {i}: {got[i]} is near {expected[i]}");
            }
        }

        var overlapping = new SdpProblem([2], [Constraint("2", (0, 0, "1"), (1, 1, "1")), Constraint("0", (0, 0, "1"), (1, 1, "-1"))]);
        IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>>? projected = Rounding.Project(overlapping, [Matrix("9/10 1/10", "1/10 13/10")]);
        Check.True(projected is not null, "overlapping conditions can be met");
        Check.Equal("1 1/10 1/10 1", string.Join(' ', projected![0].SelectMany(static r => r)), "projection onto overlapping conditions");

        GramSetup setup = SumOfSquares.Setup(Poly.Parse("2*x^4 + 2*x^3*y - x^2*y^2 + 5*y^4", ["x", "y"]));
        Check.Equal("x^2 x*y y^2", string.Join(' ', setup.Basis.Select(static m => m.Write(i => i == 0 ? "x" : "y"))), "Parrilo square terms");
        IReadOnlyList<IReadOnlyList<IReadOnlyList<Rational>>>? gram = Rounding.Project(setup.Problem, [Matrix("0 0 0", "0 0 0", "0 0 0")]);
        Check.Equal("2 1 -1/3 1 -1/3 0 -1/3 0 5", string.Join(' ', gram![0].SelectMany(static r => r)), "projection of zero onto Parrilo's conditions");
        Check.Equal(Definiteness.Indefinite, Ldl.Decompose(gram[0]).Kind, "that projection alone is not a certificate");

        var contradicting = new SdpProblem([1], [Constraint("1", (0, 0, "1")), Constraint("3", (0, 0, "2"))]);
        Check.True(Rounding.Project(contradicting, [Matrix("1")]) is null, "contradicting conditions cannot be met");
        RoundingSearch impossible = Rounding.Search(new SdpProblem([1], [Constraint("1")]), SdpLimits.Default);
        Check.Equal(SdpOutcome.NotRepresentable, impossible.Outcome, "a condition with no entries and right side 1");
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static string Write(SosResult result, string[] names) =>
        string.Join(" + ", result.Squares.Select(s => $"{s.Weight}*({s.Base.Write(names)})^2"));

    private static SdpConstraint Constraint(string rightSide, params (int Row, int Column, string Value)[] entries) =>
        new([.. entries.Select(static e => new SdpEntry(0, e.Row, e.Column, Rational.Parse(e.Value)))], Rational.Parse(rightSide));

    private static IReadOnlyList<IReadOnlyList<Rational>> Matrix(params string[] rows) =>
        [.. rows.Select(static r => (IReadOnlyList<Rational>)[.. r.Split(' ').Select(Rational.Parse)])];
}
