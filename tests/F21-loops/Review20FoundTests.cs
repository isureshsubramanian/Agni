using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;

namespace Agni.Tests.Loops;

internal static class Review20FoundTests
{
    private const string TestLoop =
        "fn need(n: Int) -> Int\n    requires n <= 10\n{\n    return n\n}\n\n"
        + "test \"loop in a test\" {\n    var x = 0\n    var i = 0\n    while i < 20\n        invariant 0 <= i and i <= 20\n        invariant x <= 10\n        decreases 20 - i\n    {\n"
        + "        x += 1\n        i += 1\n    }\n    assert need(x) == x\n}\n\n"
        + "fn main() {\n    print(\"{need(1)}\")\n}\n";

    [Test(FullGate = true)]
    private static Task Test_loop_invariant_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unproved invariant and requires", A_requires_met_only_through_an_unproved_invariant_in_a_test_loop_is_not_proved),
                ("invariant verdict", An_invariant_of_a_loop_in_a_test_gets_a_verdict),
            ],
            cancellationToken);

    private static async Task A_requires_met_only_through_an_unproved_invariant_in_a_test_loop_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(TestLoop, cancellationToken);
        PromiseVerdict need = report.Promises.Single(static p => p.Function == "need");
        Check.True(!need.Proved, "x reaches 20, so the call need(x) is safe only because of the invariant x <= 10, which is false; the requires must not be Proved (D-262 point 9)");
    }

    private static async Task An_invariant_of_a_loop_in_a_test_gets_a_verdict(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(TestLoop, cancellationToken);
        LoopVerdict? found = report.Loops.FirstOrDefault(static l => l.Promise.Text == "x <= 10" || l.Promise.Text == "invariant x <= 10");
        Check.True(found is not null, "the false invariant x <= 10 in the test loop is listed with a verdict; it was left out of the report, so verify said everything is Proved");
        Check.True(found is not null && !found.Proved, "the invariant x <= 10 is not Proved");
    }
}
