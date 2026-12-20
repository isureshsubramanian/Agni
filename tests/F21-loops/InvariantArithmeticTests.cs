using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Loops;

internal static class InvariantArithmeticTests
{
    [Test]
    private static Task Invariant_arithmetic_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("overflow in invariant", An_invariant_whose_own_arithmetic_can_overflow_is_not_proved),
                ("false invariant with safe arithmetic", A_wrong_invariant_with_safe_arithmetic_still_says_which_part_failed),
            ],
            cancellationToken);

    private static async Task An_invariant_whose_own_arithmetic_can_overflow_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn count(top: Int) -> Int\n    requires top >= 0\n    ensures result == top\n{\n    var i = 0\n    while i < top\n        invariant i + 1 > 0 and i <= top\n        decreases top - i\n    {\n        i += 1\n    }\n    return i\n}\n\n"
            + "fn small(top: Int) -> Int\n    requires top >= 0 and top <= 1000\n    ensures result == top\n{\n    var i = 0\n    while i < top\n        invariant i + 1 > 0 and i <= top\n        decreases top - i\n    {\n        i += 1\n    }\n    return i\n}\n\n"
            + "fn halves(top: Int, d: Int) -> Int\n    requires top >= 0 and top <= 1000\n{\n    var i = 0\n    while i < top\n        invariant i / d <= top\n        decreases top - i\n    {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        LoopVerdict count = Loop(report, "count", "invariant i + 1 > 0 and i <= top");
        Check.True(!count.Proved, "i + 1 may overflow while the invariant is checked");
        Check.Equal(LoopFailure.None, count.Failure, "the invariant itself is not wrong; its arithmetic is unsafe");
        Check.Contains("the invariant's own arithmetic may overflow or divide by zero", count.Reason);
        IsProved(report, "count", "ensures result == top");
        LoopProved(report, "small", "invariant i + 1 > 0 and i <= top");
        IsProved(report, "small", "ensures result == top");
        LoopVerdict halves = Loop(report, "halves", "invariant i / d <= top");
        Check.True(!halves.Proved, "i / d may divide by zero while the invariant is checked");
        Check.True(
            report.Results.Any(r => string.Equals(r.Obligation.Helper, halves.Promise.Helper, StringComparison.Ordinal) && !r.Proved
                && string.Equals(r.Obligation.Limitation, Limits.InvariantArithmetic, StringComparison.Ordinal)),
            "the divisor of i / d gets its own unproved check");
        EveryProofPassesTheKernel(report);
    }

    private static async Task A_wrong_invariant_with_safe_arithmetic_still_says_which_part_failed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn count(top: Int) -> Int\n    requires top >= 0 and top <= 1000\n{\n    var i = 0\n    while i < top\n        invariant i + 1 > 1\n        decreases top - i\n    {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        LoopFails(report, "count", "invariant i + 1 > 1", LoopFailure.Start, "fails at the start");
    }

    [Test]
    private static async Task Decreases_is_never_run_so_its_arithmetic_needs_no_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn count(top: Int) -> Int\n    requires top >= 0 and top <= 1000\n{\n    var i = 0\n    while i < top\n        invariant 0 <= i and i <= top\n        decreases top - i + 9_223_372_036_854_775_000\n    {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        LoopProved(report, "count", "decreases top - i + 9_223_372_036_854_775_000");
        Check.True(
            report.Results.All(static r => !string.Equals(r.Obligation.Limitation, Limits.InvariantArithmetic, StringComparison.Ordinal)),
            "no arithmetic check is made for decreases");
    }

    [Test]
    private static async Task An_invariant_arithmetic_overflow_really_stops_the_program(CancellationToken cancellationToken)
    {
        CoreProgram program = Lower(
            "fn count(top: Int) -> Int {\n    var i = 9_223_372_036_854_775_806\n    while i < top\n        invariant i + 1 > 0\n    {\n        i += 1\n    }\n    return i\n}\n");
        CoreRunResult run = await CoreInterpreter.CallAsync(program, "count", [long.MaxValue], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, run.Outcome, "the invariant's own addition stops the program");
        Check.Contains("whole-number overflow", run.StopMessage ?? string.Empty);
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        Check.True(!Loop(report, "count", "invariant i + 1 > 0").Proved, "so the invariant is not proved");
    }
}
