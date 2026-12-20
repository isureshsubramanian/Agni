using System.Numerics;
using Agni.Algebra;
using Agni.TestRunner;

namespace Agni.Tests.BitsNonLinear;

internal static class AlgebraBaseTests
{
    private static readonly string[] Xyz = ["x", "y", "z"];

    [Test(Smoke = true)]
    private static async Task Rational_arithmetic_is_exact_and_kept_in_lowest_terms(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Left, char Operation, string Right, string Expected)[] rows =
        [
            ("1/2", '+', "1/3", "5/6"),
            ("1/2", '+', "1/2", "1"),
            ("1/2", '-', "1/2", "0"),
            ("3/4", '-', "5/4", "-1/2"),
            ("2/3", '*', "9/4", "3/2"),
            ("-2/3", '*', "-3/2", "1"),
            ("7", '/', "-14", "-1/2"),
            ("1/3", '/', "1/3", "1"),
            ("6/-4", '+', "0", "-3/2"),
            ("-0/5", '*', "7", "0"),
            ("123456789012345678901234567890", '*', "987654321098765432109876543210", "121932631137021795226185032733622923332237463801111263526900"),
            ("1/123456789012345678901234567890", '+', "1/987654321098765432109876543210", "333667/36616405743191751385129985949287193"),
        ];
        foreach ((string left, char operation, string right, string expected) in rows)
        {
            Rational a = Rational.Parse(left);
            Rational b = Rational.Parse(right);
            Rational result = operation switch
            {
                '+' => a + b,
                '-' => a - b,
                '*' => a * b,
                _ => a / b,
            };
            string row = $"{left} {operation} {right}";
            Check.Equal(expected, result.ToString(), row);
            Check.True(result.Denominator.Sign > 0 && BigInteger.GreatestCommonDivisor(result.Numerator, result.Denominator).IsOne, $"{row} is in lowest terms");
            Check.True(result == Rational.Parse(expected) && result.GetHashCode() == Rational.Parse(expected).GetHashCode(), $"{row} equals its parsed text");
        }

        (string Value, int Sign, string Floor, string Ceiling, bool Integer)[] shapes =
        [
            ("7/2", 1, "3", "4", false),
            ("-7/2", -1, "-4", "-3", false),
            ("-4/2", -1, "-2", "-2", true),
            ("0/9", 0, "0", "0", true),
            ("1/1000", 1, "0", "1", false),
        ];
        foreach ((string value, int sign, string floor, string ceiling, bool integer) in shapes)
        {
            Rational r = Rational.Parse(value);
            Check.Equal(sign, r.Sign, value + " sign");
            Check.Equal(floor, r.Floor().ToString(System.Globalization.CultureInfo.InvariantCulture), value + " floor");
            Check.Equal(ceiling, r.Ceiling().ToString(System.Globalization.CultureInfo.InvariantCulture), value + " ceiling");
            Check.Equal(integer, r.IsInteger, value + " is whole");
        }

        string[] ascending = ["-3", "-5/2", "-1/3", "0", "1/1000", "1/3", "2/5", "1", "22/7"];
        for (int i = 1; i < ascending.Length; i++)
        {
            Rational lower = Rational.Parse(ascending[i - 1]);
            Rational higher = Rational.Parse(ascending[i]);
            Check.True(lower < higher && higher > lower && lower.CompareTo(higher) < 0 && lower != higher, $"{ascending[i - 1]} < {ascending[i]}");
        }

        foreach (string bad in new[] { "", "1/", "a", "1.5", "--1", "1/0" })
        {
            bool refused = false;
            try
            {
                _ = Rational.Parse(bad);
            }
            catch (FormatException)
            {
                refused = true;
            }
            catch (DivideByZeroException)
            {
                refused = true;
            }

            Check.True(refused, $"'{bad}' is refused");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    [Test(Smoke = true)]
    private static async Task Poly_arithmetic_is_exact_and_terms_follow_grevlex_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Left, char Operation, string Right, string Expected)[] rows =
        [
            ("x + y", '*', "x + y", "x^2 + 2*x*y + y^2"),
            ("x - y", '*', "x + y", "x^2 - y^2"),
            ("(x + y)^2", '-', "x^2 + 2*x*y + y^2", "0"),
            ("x^2*z", '+', "x*y^2", "x*y^2 + x^2*z"),
            ("1/2*x + 1/3", '*', "6", "3*x + 2"),
            ("x*y*z", '*', "z*y*x", "x^2*y^2*z^2"),
            ("x^3 - 1", '+', "1 - x^3", "0"),
            ("(x - 1)*(x^2 + x + 1)", '-', "x^3", "-1"),
            ("y + x", '+', "z", "x + y + z"),
            ("2/3*x*y - 1/4", '*', "-3/2", "-x*y + 3/8"),
            ("(a - b)", '*', "(a + b)*(a^2 + b^2)", "a^4 - b^4"),
            ("(x + y + z)^3", '-', "x^3 + y^3 + z^3", "3*x^2*y + 3*x*y^2 + 3*x^2*z + 6*x*y*z + 3*y^2*z + 3*x*z^2 + 3*y*z^2"),
        ];
        foreach ((string left, char operation, string right, string expected) in rows)
        {
            string[] names = left.Contains('a', StringComparison.Ordinal) ? ["a", "b"] : Xyz;
            Poly a = Poly.Parse(left, names);
            Poly b = Poly.Parse(right, names);
            Poly result = operation switch
            {
                '+' => a + b,
                '-' => a - b,
                _ => a * b,
            };
            string row = $"({left}) {operation} ({right})";
            Check.Equal(expected, result.Write(names), row);
            Check.True(result == Poly.Parse(expected, names), $"{row} equals its parsed text");
            Poly reversed = Poly.FromTerms(result.Terms.Reverse());
            Check.True(reversed == result && reversed.GetHashCode() == result.GetHashCode() && reversed.Write(names) == result.Write(names), $"{row} does not depend on the order terms arrive in");
            for (int i = 1; i < result.Terms.Count; i++)
            {
                Check.True(Monomial.Grevlex.Compare(result.Terms[i - 1].Monomial, result.Terms[i].Monomial) > 0, $"{row}: terms are in strictly falling grevlex order");
            }

            Rational[] point = [Rational.Parse("2/3"), Rational.Parse("-5"), Rational.Parse("7/2")];
            Rational direct = operation switch
            {
                '+' => a.Evaluate(point) + b.Evaluate(point),
                '-' => a.Evaluate(point) - b.Evaluate(point),
                _ => a.Evaluate(point) * b.Evaluate(point),
            };
            Check.Equal(direct, result.Evaluate(point), row + " at (2/3, -5, 7/2)");
        }

        (string Higher, string Lower)[] order =
        [
            ("x", "y"),
            ("y", "z"),
            ("z", "1"),
            ("x*y^2", "x^2*z"),
            ("x^2*y", "x*y^2"),
            ("y^3", "x^2*z"),
            ("x*y*z", "x*z^2"),
            ("z^3", "x^2"),
            ("x^2", "x*y"),
            ("y^2", "x*z"),
        ];
        foreach ((string higher, string lower) in order)
        {
            Monomial h = Poly.Parse(higher, Xyz).LeadingMonomial;
            Monomial l = Poly.Parse(lower, Xyz).LeadingMonomial;
            Check.True(Monomial.Grevlex.Compare(h, l) > 0 && Monomial.Grevlex.Compare(l, h) < 0, $"{higher} > {lower} in grevlex");
        }

        Monomial xy2 = Poly.Parse("x*y^2", Xyz).LeadingMonomial;
        Monomial x2z = Poly.Parse("x^2*z", Xyz).LeadingMonomial;
        Check.Equal("x^2*y^2*z", Monomial.Lcm(xy2, x2z).Write(i => Xyz[i]), "lcm");
        Check.True(xy2.Divides(Monomial.Lcm(xy2, x2z)) && !xy2.Divides(x2z), "divides");
        Check.Equal("x*z", xy2.DivideInto(Monomial.Lcm(xy2, x2z)).Write(i => Xyz[i]), "quotient");
        Check.Equal(new BigInteger(12), Poly.Parse("1/4*x + 5/6*y - 1/3", Xyz).DenominatorLcm(), "denominator lcm");
        Check.Equal("x + 3/2*y", Poly.Parse("2*x + 3*y", Xyz).MakeMonic().Write(Xyz), "monic");

        foreach (string bad in new[] { "x +", "x / y", "w", "(x", "x ^ y", "x $ y" })
        {
            bool refused = false;
            try
            {
                _ = Poly.Parse(bad, Xyz);
            }
            catch (FormatException)
            {
                refused = true;
            }

            Check.True(refused, $"'{bad}' is refused");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    [Test(Smoke = true)]
    private static async Task Ldl_is_exact_and_tells_positive_semidefinite_and_indefinite_apart(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Matrix, Definiteness Expected)[] matrices =
        [
            ("2 -1 0; -1 2 -1; 0 -1 2", Definiteness.PositiveDefinite),
            ("4 2 2; 2 5 3; 2 3 6", Definiteness.PositiveDefinite),
            ("1/2 1/3; 1/3 1/4", Definiteness.PositiveDefinite),
            ("1 1; 1 1", Definiteness.PositiveSemidefinite),
            ("0 0 0; 0 1 2; 0 2 4", Definiteness.PositiveSemidefinite),
            ("1 2 3; 2 4 6; 3 6 9", Definiteness.PositiveSemidefinite),
            ("0", Definiteness.PositiveSemidefinite),
            ("1 2; 2 1", Definiteness.Indefinite),
            ("0 1; 1 0", Definiteness.Indefinite),
            ("1 0 0; 0 -1/3 0; 0 0 1", Definiteness.Indefinite),
            ("1 1 0; 1 1 1; 0 1 1", Definiteness.Indefinite),
            ("2 1 1; 1 2 1; 1 1 -5", Definiteness.Indefinite),
        ];
        foreach ((string text, Definiteness expected) in matrices)
        {
            Rational[][] a = ReadMatrix(text);
            LdlResult result = Ldl.Decompose(a);
            Check.Equal(expected, result.Kind, text);
            int n = a.Length;
            if (expected == Definiteness.Indefinite)
            {
                IReadOnlyList<Rational> v = result.NegativeDirection ?? throw new InvalidOperationException(text + " has no direction");
                Rational value = Rational.Zero;
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        value += v[i] * a[i][j] * v[j];
                    }
                }

                Check.True(value.Sign < 0, $"{text}: vᵀAv = {value} < 0");
                continue;
            }

            Check.True(result.NegativeDirection is null, text + " has no negative direction");
            for (int i = 0; i < n; i++)
            {
                Check.True(result.Diagonal[i].Sign >= 0 && result.Lower[i][i] == Rational.One, $"{text}: d{i} >= 0 and L has 1 on its diagonal");
                for (int j = 0; j < n; j++)
                {
                    Rational sum = Rational.Zero;
                    for (int k = 0; k < n; k++)
                    {
                        sum += result.Lower[i][k] * result.Diagonal[k] * result.Lower[j][k];
                    }

                    Check.True(j <= i || result.Lower[i][j].IsZero, $"{text}: L is lower triangular");
                    Check.Equal(a[i][j], sum, $"{text}: (L D Lᵀ)[{i},{j}]");
                }
            }
        }

        (string Quadratic, bool NeverNegative, int Squares)[] quadratics =
        [
            ("x^2 + 2*x*y + y^2", true, 1),
            ("x^2 - x*y + y^2", true, 2),
            ("x^2 + y^2 + z^2 - x*y - y*z - x*z", true, 2),
            ("x^2 - 2*x + 1", true, 1),
            ("x^2 - 2*x + 3", true, 2),
            ("4*x^2 + 4*x*y + 5*y^2 - 2*y + 1/2", true, 3),
            ("0", true, 0),
            ("7", true, 1),
            ("x*y", false, 0),
            ("x^2 - 2*x", false, 0),
            ("x^2 + 3*x*y + y^2", false, 0),
            ("-1/100", false, 0),
            ("y", false, 0),
        ];
        foreach ((string text, bool neverNegative, int count) in quadratics)
        {
            Poly p = Poly.Parse(text, Xyz);
            QuadraticSquares? squares = Ldl.SumOfSquares(p);
            Check.Equal(neverNegative, squares is not null, text + " is never negative");
            if (squares is null)
            {
                continue;
            }

            Check.Equal(count, squares.Squares.Count, text + " number of squares");
            Check.True(squares.Squares.All(static s => s.Weight.Sign > 0), text + ": every weight is positive");
            Check.Equal(p, squares.Expand(), text + " equals the sum of its weighted squares");
        }

        bool refused = false;
        try
        {
            _ = Ldl.Decompose(ReadMatrix("1 2; 3 1"));
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        Check.True(refused, "a matrix that is not symmetric is refused");
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static Rational[][] ReadMatrix(string text) =>
        [.. text.Split(';').Select(static row => row.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Rational.Parse).ToArray())];
}
