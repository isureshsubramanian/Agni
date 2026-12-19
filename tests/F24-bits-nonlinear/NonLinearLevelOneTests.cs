using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Bits;

internal static class NonLinearLevelOneTests
{
    private const string Samples =
        "lemma more_costs_more(a: Int, b: Int, c: Int)\n    requires a <= b and c >= 0\n    ensures a * c <= b * c\n{ }\n\n"
        + "lemma square(x: Int) ensures x * x >= 0 { }\n\n"
        + "lemma two_squares(a: Int, b: Int)\n    ensures 2 * a * b <= a * a + b * b\n{ }\n\n"
        + "lemma spread(a: Int, b: Int, c: Int)\n    ensures a * (b + c) == a * b + a * c\n{ }\n\n"
        + "fn per_item(total: Int, count: Int) -> Int\n    requires total >= 0 and count > 0\n    requires total <= 1000000000 and count <= 1000000000\n    ensures result * count <= total and total < (result + 1) * count\n{ return total / count }\n\n"
        + "fn rest(total: Int, count: Int) -> Int\n    requires count > 0\n    ensures result < count and result > 0 - count\n{ return total % count }\n\n"
        + "fn area(w: Int, h: Int) -> Int\n    requires w >= 1 and w <= 3037000499 and h >= 1 and h <= 3037000499\n    ensures result >= 1 and result >= w\n{ return w * h }\n\n"
        + "lemma product_positive(a: Int, b: Int)\n    requires a > 0 and b > 0\n    ensures a * b > 0\n{ }\n\n"
        + "fn grows(n: Int) -> Int\n    requires n >= 1 and n <= 1000000\n    ensures result >= n\n{ return n * n }\n\n"
        + "lemma chain(x: Int, y: Int, z: Int)\n    requires y == x * x and z == y * y\n    ensures z == x * x * x * x\n{ }\n\n"
        + "lemma expand(a: Int, b: Int)\n    ensures (a + b) * (a + b) == a*a + 2*a*b + b*b\n{ }\n\n"
        + "lemma parabola(x: Int)\n    ensures x * (10 - x) <= 25\n{ }\n\n"
        + "lemma bowl(a: Int, b: Int)\n    ensures 5*a*a + 2*a*b + 3*b*b - 4*a + 6 > 0\n{ }\n\n"
        + "lemma parrilo(x: Int, y: Int)\n    ensures 2*x*x*x*x + 2*x*x*x*y - x*x*y*y + 5*y*y*y*y >= 0\n{ }\n\n"
        + "lemma cauchy(a: Int, b: Int, c: Int, d: Int)\n    ensures (a*c + b*d) * (a*c + b*d) <= (a*a + b*b) * (c*c + d*d)\n{ }\n\n"
        + "lemma circle(x: Int, y: Int)\n    requires x*x + y*y == 25 and x >= 0 and y >= 0\n    ensures x + y >= 5 and x + y <= 7\n{ }\n\n"
        + "fn mix(p: Int, q: Int) -> Int\n    requires p >= 0 and p <= 1000 and q >= 0 and q <= 1000\n    ensures result >= 0\n{ return p * p - 3 * p * q + 3 * q * q }\n";

    private const string Honest =
        "lemma r5(x: Int) ensures x * x > 0 { }\n\n"
        + "fn r6(a: Int, b: Int, c: Int) -> Int\n    requires a <= b and a >= -100 and b <= 100 and c >= -100 and c <= 100\n    ensures a * c <= b * c\n{ return 0 }\n\n"
        + "lemma r11(x: Int) ensures (x * x * x - x) % 3 == 0 { }\n\n"
        + "lemma r14(x: Int, y: Int) ensures x*x*x*x*y*y + x*x*y*y*y*y + 1 >= 3*x*x*y*y { }\n\n"
        + "lemma r15(a: Int, b: Int) ensures (a + b) * (a + b) == a*a + b*b { }\n\n"
        + "fn quotient(x: Int, y: Int) -> Int\n    requires y != 0 and x >= -1000 and x <= 1000 and y >= -1000 and y <= 1000\n    ensures result * y == x\n{ return x / y }\n";

    [Test]
    private static async Task Products_of_pairs_squares_and_division_facts_prove_the_level_one_samples(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Samples, cancellationToken);
        foreach ((string function, string promise, string rule) in (ValueTuple<string, string, string>[])
        [
            ("more_costs_more", "ensures a * c <= b * c", " mul "),
            ("square", "ensures x * x >= 0", " sq "),
            ("two_squares", "ensures 2 * a * b <= a * a + b * b", " sq "),
            ("spread", "ensures a * (b + c) == a * b + a * c", " plin "),
            ("rest", "ensures result < count and result > 0 - count", " divt "),
            ("area", "ensures result >= 1 and result >= w", " mul "),
            ("product_positive", "ensures a * b > 0", " mul "),
            ("grows", "ensures result >= n", " mul "),
            ("expand", "ensures (a + b) * (a + b) == a * a + 2 * a * b + b * b", " plin "),
            ("circle", "ensures x + y >= 5 and x + y <= 7", " mul "),
        ])
        {
            IsProved(report, function, promise);
            Check.True(
                report.Results.Any(r => r.Proved && r.Obligation.Function == function && r.Obligation.Kind == ObligationKind.Ensures && r.Certificate!.Contains(rule, StringComparison.Ordinal)),
                function + " is proved with a" + rule + "step");
        }

        ObligationResult divided = report.Results.Single(static r => r.Obligation.Function == "per_item" && r.Obligation.Kind == ObligationKind.Ensures && r.Obligation.Goal.Text.StartsWith("(and (<= (* (/ total_1 count_2) count_2) total_1)", StringComparison.Ordinal));
        Check.True(divided.Proved && divided.Certificate!.Contains(" divt ", StringComparison.Ordinal), "per_item's promise itself is proved with divt: " + divided.Reason);
        Check.True(Promise(report, "per_item", "ensures result * count <= total and total < (result + 1) * count").Proved, "per_item is Proved once its inputs have limits");
        foreach ((string function, string promise) in (ValueTuple<string, string>[])
        [
            ("chain", "ensures z == x * x * x * x"),
            ("parabola", "ensures x * (10 - x) <= 25"),
            ("bowl", "ensures 5 * a * a + 2 * a * b + 3 * b * b - 4 * a + 6 > 0"),
            ("parrilo", "ensures 2 * x * x * x * x + 2 * x * x * x * y - x * x * y * y + 5 * y * y * y * y >= 0"),
            ("cauchy", "ensures (a * c + b * d) * (a * c + b * d) <= (a * a + b * b) * (c * c + d * d)"),
            ("mix", "ensures result >= 0"),
        ])
        {
            Check.True(!Promise(report, function, promise).Proved, function + " waits for the algebra solver");
        }

        AllOverflowsProved(report, "mix");
        AllOverflowsProved(report, "area");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Level_one_never_proves_a_false_or_whole_number_only_fact(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Honest, cancellationToken);
        foreach ((string function, string promise) in (ValueTuple<string, string>[])
        [
            ("r5", "ensures x * x > 0"),
            ("r6", "ensures a * c <= b * c"),
            ("r11", "ensures (x * x * x - x) % 3 == 0"),
            ("r14", "ensures x * x * x * x * y * y + x * x * y * y * y * y + 1 >= 3 * x * x * y * y"),
            ("r15", "ensures (a + b) * (a + b) == a * a + b * b"),
            ("quotient", "ensures result * y == x"),
        ])
        {
            PromiseVerdict verdict = Promise(report, function, promise);
            Check.True(!verdict.Proved, function + " stays not sure: " + verdict.Reason);
        }

        EveryProofPassesTheKernel(report);
    }
}
