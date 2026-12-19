using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Loops;

internal static class OwnerDecision331Tests
{
    private const string NeedsThreeFunction = "fn needs_three(x: Int) -> Int\n    requires x == 3\n{\n    return x\n}\n\n";

    private const string FalseInvariant =
        NeedsThreeFunction
        + "fn after(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant t == 3\n        decreases n - i\n    {\n        i += 1\n    }\n    return needs_three(t)\n}\n";

    private const string Fixed =
        NeedsThreeFunction
        + "fn five(x: Int) -> Int\n    requires x >= 5 and x <= 5\n{\n    return needs_three(x)\n}\n";

    private const string NotKept =
        "fn needs_zero(x: Int) -> Int\n    requires x == 0\n{\n    return x\n}\n\n"
        + "fn after(n: Int) -> Int\n    requires n >= 1 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant t == 0\n        decreases n - i\n    {\n        i += 1\n        t += 1\n    }\n    return needs_zero(t)\n}\n";

    private const string TrueButHard =
        "fn needs_small(x: Int) -> Int\n    requires x >= 0 and x <= 10000\n{\n    return x\n}\n\n"
        + "fn squares(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant t == i * i\n        decreases n - i\n    {\n        t += 2 * i + 1\n        i += 1\n    }\n    return needs_small(t)\n}\n";

    private static string Relies(string invariant, string function) => "it relies on '" + invariant + "' in " + function + ", which is not proved";

    private static async Task<VerificationReport> ReplayAsLeaningAsync(CoreProgram program, CancellationToken cancellationToken)
    {
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        List<ObligationResult> leaning = [.. report.Results.Select(static r => r.Obligation.Kind == ObligationKind.Requires && !r.Proved
            ? r with { ReliesOnUnproved = true, Reason = Relies("invariant t == 3", "after") }
            : r)];
        Check.True(leaning.Any(static r => r.ReliesOnUnproved && r.Candidate is not null), "the leaning result keeps the prover's case");
        return await Counterexamples.ReplayAsync(program, Verifier.Rebuild(program, report, leaning), runMain: false, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_retry_find_keeps_its_case_for_the_replay(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(FalseInvariant, cancellationToken);
        ObligationResult call = report.Results.Single(static r => r.Obligation.Kind == ObligationKind.Requires && string.Equals(r.Obligation.Function, "after", StringComparison.Ordinal));
        Check.True(call.ReliesOnUnproved, "the call relies on the unproved invariant");
        Check.True(call.Candidate is not null, "the retry's case is kept so the replay can run it");
        Check.Equal(Relies("invariant t == 3", "after"), call.Reason, "the reason is the relies line");
    }

    [Test]
    private static async Task A_retry_find_whose_run_breaks_the_promise_is_broken_with_its_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsLeaningAsync(CoreKit.Lower(Fixed, "f21.agni"), cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = Promise(report, "needs_three", "requires x == 3");
        Check.True(verdict.IsBroken, "the run breaks the promise, so it is Broken: " + verdict.Reason);
        Check.Equal("x = 5", verdict.Counterexample!.Shown, "the inputs that break it");
        Check.True(!verdict.Reason.Contains("relies on", StringComparison.Ordinal), "a Broken promise does not say it relies on the invariant: " + verdict.Reason);
    }

    [Test]
    private static async Task A_retry_find_whose_run_stops_at_a_false_invariant_shows_the_invariant_broken(CancellationToken cancellationToken)
    {
        (string Source, string Invariant, string Callee, string Requires, LoopFailure Failure, string Words)[] rows =
        [
            (FalseInvariant, "invariant t == 3", "needs_three", "requires x == 3", LoopFailure.Start, "fails at the start when run with "),
            (NotKept, "invariant t == 0", "needs_zero", "requires x == 0", LoopFailure.Kept, "is not kept when run with "),
        ];
        foreach ((string source, string text, string callee, string requires, LoopFailure failure, string words) in rows)
        {
            CoreProgram program = CoreKit.Lower(source, "f21.agni");
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
            LoopVerdict invariant = Loop(report, "after", text);
            Check.True(invariant.IsBroken && !invariant.Proved, "the run stops at '" + text + "', so it is Broken: " + invariant.Reason);
            Check.Equal(failure, invariant.Failure, "which part of '" + text + "' fails");
            Check.Equal(words + invariant.Counterexample!.Shown, invariant.Reason, "the loop wording with the inputs");
            Check.Contains("broke its promise " + text, invariant.Counterexample.Stop);
            PromiseVerdict verdict = Promise(report, callee, requires);
            Check.True(!verdict.IsBroken && !verdict.Proved, "the run stops at the invariant first, so the call is not reported as broken");
            Check.Equal(Relies(text, "after"), verdict.Reason, "the promise keeps the relies line");
            long n = long.Parse(invariant.Counterexample.Inputs.Single().Text, System.Globalization.CultureInfo.InvariantCulture);
            CoreRunResult run = await CoreInterpreter.CallAsync(program, "after", [n], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
            Check.Contains("broke its promise " + text, run.StopMessage ?? string.Empty);
        }
    }

    [Test]
    private static async Task A_true_invariant_the_prover_cannot_show_stays_not_sure(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(TrueButHard, "f21.agni");
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        foreach (LoopVerdict loop in report.Loops)
        {
            Check.True(!loop.IsBroken, "no true invariant is reported Broken: " + loop.Promise.Text + ": " + loop.Reason);
        }

        Check.True(report.Loops.Any(static l => !l.Proved), "some invariant stays not sure");
        Check.True(report.Promises.All(static p => !p.IsBroken), "no promise is Broken");
    }
}
