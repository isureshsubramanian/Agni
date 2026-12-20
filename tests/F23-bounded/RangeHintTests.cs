using Agni.Core;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;

namespace Agni.Tests.Bounded;

internal static class RangeHintTests
{
    private const string CappedTotal = "fn capped_total(n: Int) -> Int\n    requires n <= 1000\n{\n    var total = 0\n    var i = 0\n    while i < n {\n        if total < 1000 {\n            total = total + i\n        }\n        i += 1\n    }\n    return total\n}\n";

    private const string Counted = "fn need(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\nfn all(n: Int) -> Int\n{\n    var i = 0\n    while i < n {\n        print(\"{need(i)}\")\n        i += 1\n    }\n    return 0\n}\n";

    private static List<Obligation> WithoutHints(CoreProgram program) => [.. ObligationGenerator.Generate(program).Obligations];

    [Test(Smoke = true)]
    private static async Task An_overflow_check_is_Proved_only_with_range_hints(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(CappedTotal, BoundedKit.FileName);
        Obligation sum = WithoutHints(program).First(o => o.Operation is { Operation: CoreOperation.AddInt } add && add.Arguments[0] is CoreRead { Local.Name: "total" });
        Check.True(!Verifier.Prove(sum, ProofKernel.DefaultStepBudget).Proved, "without hints total + i might go below the smallest Int");
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        ProvedKit.AllOverflowsProved(report, "capped_total");
        ProvedKit.EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task A_requires_inside_a_loop_is_Proved_only_with_range_hints(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Counted, BoundedKit.FileName);
        Obligation call = WithoutHints(program).Single(o => o.Kind == ObligationKind.Requires);
        Check.True(!Verifier.Prove(call, ProofKernel.DefaultStepBudget).Proved, "without hints i could be negative");
        ProvedKit.IsProved(Verifier.Verify(program, cancellationToken), "need", "requires x >= 0");
    }

    [Test]
    private static async Task A_loop_result_is_closed_by_hints_and_only_finishing_is_left(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = ProvedKit.Verify(
            "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        ProvedKit.NotSure(report, "count", "ensures result == n", Limits.MayNotFinish);
        Check.True(report.Results.Where(static r => r.Obligation.Kind == ObligationKind.Ensures).All(static r => r.Proved), "the return itself is proved with 0 <= i <= n");
    }

    [Test]
    private static async Task Only_hints_the_kernel_confirmed_are_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var verified = new List<VerifiedHint>();
        RangeHints.Generate(CoreKit.Lower(CappedTotal, BoundedKit.FileName), ProofKernel.DefaultStepBudget, verified, cancellationToken);
        List<string> texts = [.. verified.Select(static h => h.Text)];
        Check.Contains("total before the loop <= total", string.Join("; ", texts));
        Check.True(!texts.Contains("total <= total before the loop"), "total grows, so 'total <= its start' is dropped: " + string.Join("; ", texts));
    }

    [Test]
    private static async Task A_hint_that_does_not_stay_true_is_dropped(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source = "fn odd_steps(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result <= n\n{\n    var i = 0\n    while i < n {\n        i = i + 2\n    }\n    return i\n}\n";
        var verified = new List<VerifiedHint>();
        RangeHints.Generate(CoreKit.Lower(Source, BoundedKit.FileName), ProofKernel.DefaultStepBudget, verified, cancellationToken);
        Check.True(!verified.Any(static h => h.Text == "i <= n"), "i <= n is not kept when i steps by 2");
        VerificationReport report = ProvedKit.Verify(Source, cancellationToken);
        Check.True(report.Results.Where(static r => r.Obligation.Kind == ObligationKind.Ensures).Any(static r => !r.Proved), "the return is not proved: n = 1 gives 2");
    }
}
