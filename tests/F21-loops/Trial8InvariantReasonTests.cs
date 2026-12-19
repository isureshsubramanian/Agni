using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;

namespace Agni.Tests.Loops;

internal static class Trial8InvariantReasonTests
{
    private const string Overdue = "record Loan {\n    book_id: Int\n    due_day: Int\n}\n\nfn overdue(loans: List<Loan>, today: Int) -> List<Loan>\n    ensures result.length <= loans.length\n    ensures forall l in result: l.due_day < today\n{\n    var late: List<Loan> = []\n    var i = 0\n    while i < loans.length\n        invariant 0 <= i and i <= loans.length\n        invariant late.length <= i\n        invariant forall l in late: l.due_day < today\n        decreases loans.length - i\n    {\n        if loans[i].due_day < today {\n            mut late.push(loans[i])\n        }\n        i += 1\n    }\n    return late\n}\n\nfn main() {\n    print(\"{overdue([Loan(book_id: 1, due_day: 3)], 5).length}\")\n}\n";

    [Test(FullGate = true)]
    private static Task Invariant_start_reason_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unsupported record fields", An_invariant_the_prover_cannot_follow_leads_with_that_cause),
                ("false at entry", An_invariant_with_a_real_starting_case_still_fails_at_the_start),
            ],
            cancellationToken);

    private static async Task An_invariant_the_prover_cannot_follow_leads_with_that_cause(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Overdue, cancellationToken);
        LoopVerdict verdict = Loop(report, "overdue", "invariant forall l in late: l.due_day < today");
        Check.True(!verdict.Proved, "the invariant over fields of records in a list is not sure");
        Check.Equal(
            "it depends on fields of records inside a list or set, which the prover does not follow yet, so it was not checked when the loop is first reached",
            verdict.Reason,
            "reason");
        Check.DoesNotContain("fails at the start", verdict.Reason);
        LoopProved(report, "overdue", "invariant late.length <= i");
    }

    private static async Task An_invariant_with_a_real_starting_case_still_fails_at_the_start(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    while i < n\n        invariant i >= 1\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        LoopFails(report, "count", "invariant i >= 1", LoopFailure.Start, "fails at the start: it may be false when the loop is first reached");
    }
}
