using System.Text.RegularExpressions;
using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class Trial8ProductTests
{
    private const string TwoProducts = "comparing two products needs non-linear arithmetic";

    private const string Fines = "type Rate = Int where value >= 0 and value <= 1000\n\nlemma later_costs_more(early: Int, late: Int, rate: Rate)\n    requires early >= 0 and early <= 100000\n    requires early <= late and late <= 100000\n    ensures early * rate <= late * rate\n{\n    calc { early * rate <= late * rate }\n}\n\nfn capped(raw: Int, cap: Int) -> Int\n    requires raw >= 0 and cap >= 0\n    ensures result <= raw and result <= cap\n{\n    if raw > cap {\n        return cap\n    }\n    return raw\n}\n\nlemma capped_never_shrinks(small: Int, big: Int, cap: Int)\n    requires small <= big\n    requires small >= 0 and cap >= 0\n    ensures capped(small, cap) <= capped(big, cap)\n{\n    calc { capped(small, cap) <= small <= big }\n}\n\nfn fine(days_late: Int, rate: Rate, cap: Int) -> Int\n    requires days_late >= 0 and days_late <= 100000\n    requires cap >= 0 and cap <= 100000000\n    ensures result >= 0 and result <= cap\n{\n    return capped(days_late * rate, cap)\n}\n\nfn fine_for_later(days_late: Int, extra: Int, rate: Rate, cap: Int) -> Int\n    requires days_late >= 0 and days_late <= 100000\n    requires extra >= 0 and extra <= 100000\n    requires cap >= 0 and cap <= 100000000\n    ensures result >= 0\n{\n    capped_never_shrinks(days_late * rate, (days_late + extra) * rate, cap)\n    return capped((days_late + extra) * rate, cap)\n}\n\nfn main() {\n    print(\"{fine(5, 25, 100)} {fine_for_later(5, 3, 25, 1000)}\")\n}\n";

    [Test(FullGate = true)]
    private static Task Product_reasoning_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("comparison by pairs", Comparing_two_products_is_proved_by_products_of_pairs),
                ("distributivity and limits of pairs", The_distributive_law_is_proved_and_a_product_comparison_beyond_pairs_names_it),
                ("unbounded product", A_single_product_without_limits_names_the_limits_rule),
                ("reason wording", No_reason_names_a_feature_number),
            ],
            cancellationToken);

    private static async Task Comparing_two_products_is_proved_by_products_of_pairs(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Fines, cancellationToken);
        ProofStepVerdict step = report.ProofSteps.First(s => string.Equals(s.Function, "later_costs_more", StringComparison.Ordinal));
        Check.True(step.Proved, "early * rate <= late * rate follows from (late - early) * rate >= 0: " + step.Reason);
        IsProved(report, "capped_never_shrinks", "requires small <= big");
        EveryProofPassesTheKernel(report);
    }

    private static async Task The_distributive_law_is_proved_and_a_product_comparison_beyond_pairs_names_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma split(early: Int, late: Int, rate: Int)\n    requires early >= 0 and early <= 1000 and late >= 0 and late <= 1000 and rate >= 0 and rate <= 1000\n    ensures early * rate + (late - early) * rate == late * rate\n{\n    calc { early * rate + (late - early) * rate == late * rate }\n}\n\n"
            + "lemma cauchy(a: Int, b: Int, c: Int, d: Int)\n    ensures (a*c + b*d) * (a*c + b*d) <= (a*a + b*b) * (c*c + d*d)\n{\n    calc { (a*c + b*d) * (a*c + b*d) <= (a*a + b*b) * (c*c + d*d) }\n}\n",
            cancellationToken);
        ProofStepVerdict step = report.ProofSteps.First(s => string.Equals(s.Function, "split", StringComparison.Ordinal));
        Check.True(step.Proved, "the distributive law is proved: " + step.Reason);
        ProofStepVerdict open = report.ProofSteps.First(s => string.Equals(s.Function, "cauchy", StringComparison.Ordinal));
        Check.True(!open.Proved, "Cauchy-Schwarz needs the algebra solver");
        Check.Contains(TwoProducts, open.Reason);
        EveryProofPassesTheKernel(report);
    }

    private static async Task A_single_product_without_limits_names_the_limits_rule(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn scale(q: Int, p: Int) -> Int\n    requires q >= 0 and q <= 1000 and p >= 0\n{\n    return q * p\n}\n", cancellationToken);
        OverflowVerdict overflow = Overflows(report, "scale")[0];
        Check.True(!overflow.Proved, "q * p is not proved to fit");
        Check.Contains("a product is proved only from known limits on both values", overflow.Reason);
        Check.DoesNotContain("comparing two products", overflow.Reason);
    }

    private static async Task No_reason_names_a_feature_number(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Fines + "\nfn half(x: Float) -> Float\n    ensures result == x / 2.0\n{\n    return x / 2.0\n}\n\nfn low(x: Int) -> Int\n    ensures result >= 0\n{\n    return x & 255\n}\n",
            cancellationToken);
        var feature = new Regex(@"\bF[0-9]{2}\b", RegexOptions.None, TimeSpan.FromSeconds(1));
        foreach (string reason in report.Promises.Select(static p => p.Reason).Concat(report.Overflows.Select(static o => o.Reason))
            .Concat(report.Loops.Select(static l => l.Reason)).Concat(report.ProofSteps.Select(static s => s.Reason)))
        {
            Check.True(!feature.IsMatch(reason), "no feature number in: " + reason);
        }
    }
}
