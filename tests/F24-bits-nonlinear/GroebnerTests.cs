using Agni.Algebra;
using Agni.TestRunner;

namespace Agni.Tests.BitsNonLinear;

internal static class GroebnerTests
{
    private static readonly string[] Xyz = ["x", "y", "z"];

    private static readonly string[] Six = ["x", "y", "z", "u", "v", "w"];

    private static readonly string[] RandomQuartics =
    [
        "-3*x^2*z^2 + 2*x*w - 9*y - 15*z - 4",
        "6*z*u^2*w + 4*y^2*z + 8*x^2*w + 3*y*z - 7*v^2 + 8*u*w + 2*v*w + 1",
        "-2*x^2*z*w + 5*x*y*u*w + 2*x*y*w^2 + 4*x*z*w + 3*u*v*w + 7*z*w^2 - 7",
        "-9*y^2*v^2 + x*z*u*w - 4*x*y*v - 4*v*w^2 - 9*y^2 + 2*x*w - 10",
        "x*v^3 + 4*x*u^2*w + 3*x^2*v*w - 6*x + 5*w - 1",
        "-6*x*z^2*w + y*u*w^2 + 5*z*u*w - u*v - 5*w^2 - 3",
        "7*x*z*v^2 + 2*x*y*v + 5*y*v^2 - 3*v^2*w + 10*y + 12",
        "x*z*u^2 - z*u^2*v - 7*z*u*v*w + x*w + u*w + u + 14",
        "-6*x*y*u*v - 6*x*v^3 + 5*z*u*w - 7*u*v + u*w - 2*v*w + y + 7",
        "x^3*w + 2*y*z*u - 8*z*v*w + 8*z*v - 7*y*w + y - 3",
    ];

    private static readonly string[] GrowingCoefficients =
    [
        "x^2*y*z - u*v - 2*w + 2",
        "y^2*z*u - v*w - 3*x + 3",
        "z^2*u*v - w*x - 5*y + 5",
        "u^2*v*w - x*y - 7*z + 7",
        "v^2*w*x - y*z - 11*u + 11",
        "w^2*x*y - z*u - 13*v + 13",
        "x*y*z*u - v - w^2 + 1",
        "y*z*u*v - w - x^2 + 1",
        "z*u*v*w - x - y^2 + 1",
        "u*v*w*x - y - z^2 + 1",
    ];

    private static readonly string Wide = (System.Numerics.BigInteger.Pow(2, 4096) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string WideSquared = System.Numerics.BigInteger.Pow(System.Numerics.BigInteger.Pow(2, 4096) - 1, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Test]
    private static async Task Groebner_bases_of_textbook_systems_carry_cofactors_that_expand_back(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string[] Equations, string[] Expected)[] rows =
        [
            ("Cox-Little-O'Shea 2.7", ["x^3 - 2*x*y", "x^2*y - 2*y^2 + x"], ["x^2", "x*y", "y^2 - 1/2*x"]),
            ("twisted cubic", ["y - x^2", "z - x^3"], ["x^2 - y", "x*y - z", "y^2 - x*z"]),
            ("cyclic 3", ["x + y + z", "x*y + y*z + z*x", "x*y*z - 1"], ["z^3 - 1", "y^2 + y*z + z^2", "x + y + z"]),
            ("square chain", ["y - x^2", "z - y^2"], ["x^2 - y", "y^2 - z"]),
            ("contradiction", ["x*y - 1", "x"], ["1"]),
            ("contradiction with fractions", ["1/2*x*y - 1/3", "y^2"], ["1"]),
            ("one divides the other", ["x^2 - 1", "x - 1"], ["x - 1"]),
            ("zero and repeats", ["0", "2*x - 2", "x - 1"], ["x - 1"]),
            ("no equations", [], []),
        ];
        foreach ((string name, string[] equationTexts, string[] expected) in rows)
        {
            Poly[] equations = [.. equationTexts.Select(static t => Poly.Parse(t, Xyz))];
            GroebnerBasis basis = Groebner.Basis(equations);
            Check.True(basis.IsComplete, name + " finishes");
            Check.Equal(string.Join(" | ", expected), Text(basis.Elements.Select(static e => e.Value), Xyz), name + " reduced basis");
            Check.Equal(expected.Length == 1 && expected[0] == "1", basis.IsWholeRing, name + " is the whole ring");
            foreach (GroebnerElement element in basis.Elements)
            {
                Check.Equal(equations.Length, element.Cofactors.Count, name + " one cofactor per equation");
                Check.Equal(element.Value, element.Expand(equations), $"{name}: {element.Value} equals the sum of its cofactors times the equations");
            }

            GroebnerBasis again = Groebner.Basis(equations);
            Check.Equal(Text(basis.Elements.SelectMany(static e => e.Cofactors.Prepend(e.Value)), Xyz), Text(again.Elements.SelectMany(static e => e.Cofactors.Prepend(e.Value)), Xyz), name + " is deterministic");
            Check.Equal(basis.Steps, again.Steps, name + " uses the same steps each time");
            foreach (Poly equation in equations)
            {
                Check.Equal(MembershipOutcome.Member, Groebner.Member(equations, equation).Outcome, $"{name}: {equation} is in its own ideal");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    [Test]
    private static async Task Ideal_membership_gives_checked_integer_cofactors_or_says_why_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        GroebnerLimits small = GroebnerLimits.Default;
        GroebnerLimits tinyNumbers = GroebnerLimits.Default with { MaxBits = 4 };
        (string Name, string[] Equations, string Target, GroebnerLimits Limits, MembershipOutcome Outcome, GroebnerStop Stop, string? Multiplier, string Used)[] rows =
        [
            ("A1 chain", ["y - x^2", "z - y^2"], "z - x^4", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0 1"),
            ("twisted cubic y^3 = z^2", ["y - x^2", "z - x^3"], "y^3 - z^2", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0 1"),
            ("twisted cubic x*z = y^2", ["y - x^2", "z - x^3"], "x*z - y^2", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0 1"),
            ("difference of squares", ["2*x - 1"], "4*x^2 - 1", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0"),
            ("fraction target", ["2*x - 1"], "x - 1/2", small, MembershipOutcome.Member, GroebnerStop.None, "2", "0"),
            ("x - 1 gives x^2 - 1", ["x - 1"], "x^2 - 1", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0"),
            ("contradiction", ["2*x - 1", "x"], "1", small, MembershipOutcome.Member, GroebnerStop.None, "1", "0 1"),
            ("contradiction needing 7", ["2*x - 3", "3*x - 1"], "1", small, MembershipOutcome.Member, GroebnerStop.None, "7", "0 1"),
            ("zero target, no equations", [], "(x + y)^2 - x^2 - 2*x*y - y^2", small, MembershipOutcome.Member, GroebnerStop.None, "1", ""),
            ("x^2 - 1 does not give x - 1", ["x^2 - 1"], "x - 1", small, MembershipOutcome.NotMember, GroebnerStop.None, null, ""),
            ("nothing gives x^2 - x", [], "x^2 - x", small, MembershipOutcome.NotMember, GroebnerStop.None, null, ""),
            ("x^2 and y^2 do not give x*y", ["x^2", "y^2"], "x*y", small, MembershipOutcome.NotMember, GroebnerStop.None, null, ""),
            ("twisted cubic does not give x = y", ["y - x^2", "z - x^3"], "x - y", small, MembershipOutcome.NotMember, GroebnerStop.None, null, ""),
            ("consistent system is not a contradiction", ["x*y - 1", "x - 1"], "1", small, MembershipOutcome.NotMember, GroebnerStop.None, null, ""),
            ("step budget", ["x + y + z", "x*y + y*z + z*x", "x*y*z - 1"], "z^3 - 1", new GroebnerLimits(200, 12, 3), MembershipOutcome.Unknown, GroebnerStop.Steps, null, ""),
            ("basis cap, answer not reached", ["y - x^2", "z - x^3"], "y^2 - x*z", new GroebnerLimits(2, 12, 50_000), MembershipOutcome.Unknown, GroebnerStop.BasisSize, null, ""),
            ("basis cap, answer still found", ["y - x^2", "z - x^3"], "x^2*y - y^2", new GroebnerLimits(2, 12, 50_000), MembershipOutcome.Member, GroebnerStop.BasisSize, "1", "0"),
            ("degree cap, answer not reached", ["y - x^2", "z - x^3"], "x^3 - z", new GroebnerLimits(200, 2, 50_000), MembershipOutcome.Unknown, GroebnerStop.Degree, null, ""),
            ("degree cap, answer still found", ["y - x^2", "z - x^3"], "x^2*y - y^2", new GroebnerLimits(200, 2, 50_000), MembershipOutcome.Member, GroebnerStop.Degree, "1", "0"),
            ("unused equations are left out", ["z^2 + 1", "x - 1", "y^2 + 3"], "x^2 - 1", small, MembershipOutcome.Member, GroebnerStop.None, "1", "1"),
            ("only the needed equation is kept", ["x^2 + y^2 + z^2", "z - 1", "y - x"], "y^2 - x^2", small, MembershipOutcome.Member, GroebnerStop.None, "1", "2"),
            ("random quartics stop on the size-charged budget", RandomQuartics, "1", small, MembershipOutcome.Unknown, GroebnerStop.Steps, null, ""),
            ("growing coefficients stop on the size-squared budget", GrowingCoefficients, "1", small, MembershipOutcome.Unknown, GroebnerStop.Steps, null, ""),
            ("one 8,192-bit step costs bits squared, past 100 units", ["x - " + Wide], "x^2 - " + WideSquared, new GroebnerLimits(200, 12, 100), MembershipOutcome.Unknown, GroebnerStop.Steps, null, ""),
            ("one 8,192-bit step fits the default budget", ["x - " + Wide], "x^2 - " + WideSquared, small, MembershipOutcome.Member, GroebnerStop.None, "1", "0"),
            ("a number passes the size limit", ["7*x - 3", "5*x - 11"], "1", tinyNumbers, MembershipOutcome.Unknown, GroebnerStop.NumberSize, null, ""),
            ("an input number passes the size limit", ["123*x - 1"], "x", tinyNumbers, MembershipOutcome.Unknown, GroebnerStop.NumberSize, null, ""),
            ("a target number passes the size limit", ["x - 1"], "100*x - 100", tinyNumbers, MembershipOutcome.Unknown, GroebnerStop.NumberSize, null, ""),
            ("cofactor degree cap", ["y - x^2", "z - x^3"], "x^6 - z^2", GroebnerLimits.Default with { MaxCofactorDegree = 1 }, MembershipOutcome.Unknown, GroebnerStop.CofactorDegree, null, ""),
            ("cofactor terms cap", ["y - x^2", "z - x^3"], "x^6 - z^2", GroebnerLimits.Default with { MaxCofactorTerms = 1 }, MembershipOutcome.Unknown, GroebnerStop.CofactorSize, null, ""),
            ("cofactor degree cap on the final certificate", ["y - x^2", "z - x^3"], "x^6 - z^2", GroebnerLimits.Default with { MaxCofactorDegree = 3 }, MembershipOutcome.Unknown, GroebnerStop.CofactorDegree, null, ""),
            ("cofactor caps at the edge", ["y - x^2", "z - x^3"], "x^6 - z^2", GroebnerLimits.Default with { MaxCofactorDegree = 4, MaxCofactorTerms = 2 }, MembershipOutcome.Member, GroebnerStop.None, "1", "0 1"),
        ];
        foreach ((string name, string[] equationTexts, string targetText, GroebnerLimits limits, MembershipOutcome outcome, GroebnerStop stop, string? multiplier, string used) in rows)
        {
            Poly[] equations = [.. equationTexts.Select(static t => Poly.Parse(t, Six))];
            Poly target = Poly.Parse(targetText, Six);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MembershipResult result = Groebner.Member(equations, target, limits);
            clock.Stop();
            Check.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{name}: stops in {clock.Elapsed.TotalSeconds:F2} s");
            Check.Equal(outcome, result.Outcome, name);
            Check.Equal(stop, result.Stop, name + " stop reason");
            Check.Equal(stop.Reason(), result.Reason, name + " reason text");
            Check.True(result.Steps <= limits.MaxSteps, $"{name}: {result.Steps} steps within {limits.MaxSteps}");
            Check.Equal(result.Used.Count, result.Cofactors.Count, name + " one cofactor per used equation");
            Check.True(result.Cofactors.All(static c => !c.IsZero), name + " no zero cofactor is kept");
            Check.True(result.Cofactors.All(c => c.TotalDegree <= limits.MaxCofactorDegree && c.Terms.Count <= limits.MaxCofactorTerms), name + " cofactors within the kernel limits");
            Check.Equal(used, string.Join(" ", result.Used), name + " equations used, unused ones left out");
            IntegerCertificate? certificate = result.ToIntegerCertificate();
            Check.Equal(multiplier, certificate?.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture), name + " multiplier d in d*p = sum c_i*h_i");
            if (outcome == MembershipOutcome.Member)
            {
                Check.Equal(target, Groebner.Combine(result.Cofactors, result.Used, equations), name + " cofactors expand to the target");
                Check.True(certificate is not null && certificate.Holds(target, equations), name + " integer certificate holds");
            }
            else if (outcome == MembershipOutcome.NotMember)
            {
                Check.True(!result.Remainder.IsZero, $"{name}: remainder {result.Remainder} is not zero");
            }
        }

        string[] reasons = [.. Enum.GetValues<GroebnerStop>().Select(static s => s.Reason())];
        Check.Equal(reasons.Length, reasons.Distinct().Count(), "every stop has its own fixed reason text");
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static string Text(IEnumerable<Poly> polys, string[] names) => string.Join(" | ", polys.Select(p => p.Write(names)));
}
