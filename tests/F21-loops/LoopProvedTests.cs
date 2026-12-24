using Agni.Core;
using Agni.Kernel;
using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Loops;

internal static class LoopProvedTests
{
    private const string Shrinking =
        "fn count_up(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n";

    [Test(Smoke = true)]
    private static Task Loop_sample_proofs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("largest value sample", The_largest_value_sample_checks_quantified_promises),
                ("loops sample with kernel checks", The_loops_sample_proves_its_promises_and_passes_the_kernel),
            ],
            cancellationToken);

    private static async Task The_largest_value_sample_checks_quantified_promises(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("correct maximum", static async rowToken =>
            {
                VerificationReport report = LoopKit.Verify(await LoopKit.SampleAsync("largest", rowToken).ConfigureAwait(false), rowToken);
                IsProved(report, "largest", "ensures forall v in values: v <= result");
                IsProved(report, "largest", "ensures exists v in values: v == result");
                LoopProved(report, "largest", "invariant forall v in values[0..i]: v <= best");
                LoopProved(report, "largest", "decreases values.length - i");
                EverythingProved(report);
                EveryProofPassesTheKernel(report);
            }),
            ("strict upper bound", static async rowToken =>
            {
                VerificationReport report = LoopKit.Verify(
                    (await LoopKit.SampleAsync("largest", rowToken).ConfigureAwait(false)).Replace("ensures forall v in values: v <= result", "ensures forall v in values: v < result", StringComparison.Ordinal),
                    rowToken);
                NotSure(report, "largest", "ensures forall v in values: v < result", "the prover found a case it could not rule out");
            }),
            ("inline addition in a quantified alternative", static rowToken =>
            {
                VerificationReport report = LoopKit.Verify("""
                    fn adjacent(xs: List<Int>, start: Int, next: Int) -> List<Int>
                        requires start < 9223372036854775807
                        requires next == start + 1
                        requires forall p in xs: p == start or p == next
                        ensures forall p in result: p == start or p == start + 1
                    {
                        return xs
                    }
                    """, rowToken);
                IsProved(report, "adjacent", "ensures forall p in result: p == start or p == start + 1");
                EveryProofPassesTheKernel(report);
                return Task.CompletedTask;
            }),
            ("written list at many returns", static async rowToken =>
            {
                await Task.Yield();
                string items = string.Join(", ", Enumerable.Repeat("\"ok\"", 32));
                string promise = "ensures forall item in [" + items + "]: item == \"ok\" and result >= 0";
                string returns = string.Concat(Enumerable.Range(0, 63).Select(static i =>
                    FormattableString.Invariant($"    if n == {i} {{\n        return {i}\n    }}\n")));
                VerificationReport report = LoopKit.Verify(
                    "fn choose(n: Int) -> Int\n    " + promise + "\n{\n" + returns + "    return 63\n}\n", rowToken);
                IsProved(report, "choose", promise);
                EveryProofPassesTheKernel(report);
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task The_loops_sample_proves_its_promises_and_passes_the_kernel(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("sample verdicts", static async rowToken =>
            {
                VerificationReport report = LoopKit.Verify(await LoopKit.SampleAsync("proved", rowToken).ConfigureAwait(false), rowToken);
                EverythingProved(report);
                Check.Equal(9, report.Promises.Count, "promises in the sample");
                Check.Equal(9, report.Loops.Count, "loop promises in the sample");
                Check.True(report.Overflows.All(static o => o.Proved), "every overflow check is proved");
                EveryProofPassesTheKernel(report);
            }),
            ("kernel replay", static async rowToken =>
            {
                VerificationReport report = LoopKit.Verify(await LoopKit.SampleAsync("proved", rowToken).ConfigureAwait(false), rowToken);
                int quantified = 0;
                foreach (ObligationResult result in report.Results.Where(static r => r.Proved))
                {
                    quantified += result.Certificate!.Contains(" inst ", StringComparison.Ordinal) || result.Certificate.Contains(" witness ", StringComparison.Ordinal) ? 1 : 0;
                    KernelResult again = ProofKernel.Check(result.Obligation.Goal.Text, [.. result.Obligation.Assumptions.Select(static a => a.Text)], result.Certificate);
                    Check.True(again.IsAccepted, again.Reason);
                }

                Check.True(quantified > 0, "some proofs use the existing inst and witness rules");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task A_while_loop_with_decreases_turns_may_not_finish_into_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(Shrinking, cancellationToken);
        IsProved(report, "count_up", "ensures result == n");
        VerificationReport open = LoopKit.Verify(Shrinking.Replace("        decreases n - i\n", string.Empty, StringComparison.Ordinal), cancellationToken);
        NotSure(open, "count_up", "ensures result == n", "a while loop has no decreases line");
    }

    [Test]
    private static async Task A_function_that_calls_itself_with_decreases_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Down = "fn down(n: Int) -> Int\n    requires n >= 0\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n";
        VerificationReport report = LoopKit.Verify(Down, cancellationToken);
        IsProved(report, "down", "ensures result == 0");
        LoopProved(report, "down", "decreases n");
        VerificationReport open = LoopKit.Verify(Down.Replace("    decreases n\n", string.Empty, StringComparison.Ordinal), cancellationToken);
        NotSure(open, "down", "ensures result == 0", "it calls itself and has no decreases line");
        const string Body = "    fn down(n: Int) -> Int\n        requires n >= 0\n        ensures result == 0\n        decreases n\n    {\n        if n == 0 {\n            return 0\n        }\n        return down(n - 1)\n    }\n}\n";
        const string Field = "record Counter {\n    left: Int\n\n    fn down() -> Int\n        requires left >= 0\n        ensures result == 0\n        decreases left\n    {\n        if left == 0 {\n            return 0\n        }\n        return Counter(left: left - 1).down()\n    }\n}\n";
        foreach ((string source, string measure) in (ValueTuple<string, string>[])
        [
            ("record Counter {\n    step: Int\n\n" + Body, "decreases n"),
            ("record Counter<T> {\n    item: T\n\n" + Body, "decreases n"),
            ("keeper Counter {\n    var held: Int\n\n" + Body, "decreases n"),
            (Field, "decreases left"),
        ])
        {
            VerificationReport inRecord = LoopKit.Verify(source, cancellationToken);
            IsProved(inRecord, "Counter.down", "ensures result == 0");
            LoopProved(inRecord, "Counter.down", measure);
        }
    }

    [Test]
    private static async Task Functions_that_call_each_other_are_not_sure_to_finish(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn even(n: Int) -> Bool\n    requires n >= 0\n    ensures result or not result\n{\n    if n == 0 {\n        return true\n    }\n    return odd(n - 1)\n}\n\n"
            + "fn odd(n: Int) -> Bool\n    requires n >= 0\n{\n    if n == 0 {\n        return false\n    }\n    return even(n - 1)\n}\n",
            cancellationToken);
        NotSure(report, "even", "ensures result or not result", "it calls itself through another function");
        VerificationReport half = LoopKit.Verify(
            "fn f(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    let _ = g(5)\n    return f(n - 1)\n}\n\n"
            + "fn g(n: Int) -> Int\n    requires n >= 0\n{\n    return f(n)\n}\n",
            cancellationToken);
        LoopVerdict line = LoopKit.Loop(half, "f", "decreases n");
        Check.True(!line.Proved, "f comes back through g with a larger value");
        Check.Contains("every function in that circle needs a decreases line", line.Reason);
        const string Head = "fn f(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n";
        const string Measure = "    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n";
        const string Again = "    return f(n - 1)\n}\n";
        foreach ((string label, string source, string function, string through) in (ValueTuple<string, string, string, string>[])
        [
            ("own ensures", Head + "    ensures n < 5 or f(n - 5) >= 0 or 1 == 1\n" + Measure + Again, "f", "through its own 'ensures n < 5 or f(n - 5) >= 0 or 1 == 1'"),
            ("requires of a called function", Head + Measure + "    let a = g(n - 1)\n" + Again + "\nfn g(n: Int) -> Int\n    requires f(n) == f(n)\n{\n    return n\n}\n", "f", "through 'requires f(n) == f(n)' of g"),
            ("loop invariant", Head + Measure + "    var i = 0\n    while i < 2\n        invariant i <= 2\n        invariant f(n - 1) == f(n - 1)\n        decreases 2 - i\n    {\n        i += 1\n    }\n" + Again, "f", "through its own 'invariant f(n - 1) == f(n - 1)'"),
            ("inline function", Head + Measure + "    let g = fn(x: Int) -> Int { f(n - 1) }\n    let a = g(1)\n" + Again, "f", "through the inline function on line 8"),
            ("lemma with a decreases line", Head + Measure + "    fact(n - 1)\n" + Again + "\nlemma fact(n: Int)\n    requires n >= 0 and n <= 1000\n    ensures f(n) == f(n)\n    decreases n\n{\n    if n > 0 {\n        fact(n - 1)\n    }\n}\n", "f", "through 'ensures f(n) == f(n)' of fact"),
        ])
        {
            VerificationReport circle = LoopKit.Verify(source, cancellationToken);
            LoopVerdict open = LoopKit.Loop(circle, function, "decreases n");
            Check.True(!open.Proved, label + ": still not proved");
            Check.Contains(through, open.Reason);
            Check.DoesNotContain("every function in that circle needs a decreases line", open.Reason);
            Check.True(circle.Results.All(static r => r.Reason?.Contains('$', StringComparison.Ordinal) != true), label + ": no reason shows an internal name");
        }

        foreach ((string argument, bool shrinks) in (ValueTuple<string, bool>[])[("n - 1", true), ("n", false), ("5", false), ("match n {\n        0 => 0\n        else => n\n    }", false)])
        {
            foreach (string tasks in (string[])["let (a, b) = await parallel { f(" + argument + "), f(0) }", "let a = await parallel for x in [1] { f(" + argument + ") }"])
            {
                LoopVerdict parallel = LoopKit.Loop(LoopKit.Verify("async " + Head + Measure + "    " + tasks + "\n    return 0\n}\n", cancellationToken), "f", "decreases n");
                Check.Equal(shrinks, parallel.Proved, tasks + ": " + parallel.Reason);
            }
        }

        foreach ((string body, bool shrinks) in (ValueTuple<string, bool>[])[("let h = f\n    return h(n)", false), ("return apply(f, n)", false), ("return apply(fn(x: Int) -> Int { x }, n)", true)])
        {
            LoopVerdict value = LoopKit.Loop(LoopKit.Verify("fn f(n: Int) -> Int\n    decreases n\n{\n    if n <= 0 {\n        return 0\n    }\n    let a = f(n - 1)\n    " + body + "\n}\n\nfn apply(g: fn(Int) -> Int, n: Int) -> Int {\n    return g(n)\n}\n", cancellationToken), "f", "decreases n");
            Check.Equal(shrinks, value.Proved, body + ": " + value.Reason);
        }
    }

    [Test(Smoke = true)]
    private static async Task Invariant_failure_verdicts(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Invariant, LoopFailure Failure, string Reason,
            Action<VerificationReport> CheckRemainingProofs)[] rows =
        [
            ("false at entry", Shrinking.Replace("invariant 0 <= i", "invariant 1 <= i", StringComparison.Ordinal),
                "count_up", "invariant 1 <= i and i <= n", LoopFailure.Start, "fails at the start",
                static report =>
                {
                    IsProved(report, "count_up", "ensures result == n");
                    EveryProofPassesTheKernel(report);
                }),
            ("not preserved",
                "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n{\n    var i = 0\n    while i < n\n        invariant i <= 5\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n",
                "count", "invariant i <= 5", LoopFailure.Kept, "is not kept",
                static report => LoopProved(report, "count", "decreases n - i")),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, async token =>
            {
                await Task.Yield();
                VerificationReport report = LoopKit.Verify(row.Source, token);
                LoopFails(report, row.Function, row.Invariant, row.Failure, row.Reason);
                row.CheckRemainingProofs(report);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Invalid_decreases_measures_explain_why_termination_is_unproved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Spin = "fn spin(n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return spin(n)\n}\n";
        const string InRecord = "record Counter {\n    left: Int\n\n    fn spin(n: Int) -> Int\n        requires n >= 0 and n <= 10\n        ensures result == 0\n        decreases n\n    {\n        if n == 0 {\n            return 0\n        }\n        return spin(n)\n    }\n}\n";
        (string Label, string Source, string Function, string Measure, string Reason, string? Promise, string? PromiseReason)[] cases =
        [
            ("non-shrinking call in a record", InRecord,
                "Counter.spin", "decreases n", "at the call on " + Position(InRecord, "spin(n)\n"), "ensures result == 0",
                "that it always finishes is not proved"),
            ("increasing loop measure", Shrinking.Replace("decreases n - i", "decreases i", StringComparison.Ordinal),
                "count_up", "decreases i", "one time round the loop may not make it smaller", "ensures result == n",
                "that it always finishes is not proved: 'decreases i' does not shrink"),
            ("negative loop measure", Shrinking.Replace("decreases n - i", "decreases 0 - i", StringComparison.Ordinal),
                "count_up", "decreases 0 - i", "it may be below 0 while the loop goes on", null, null),
            ("non-shrinking recursive call", Spin,
                "spin", "decreases n", "at the call on " + Position(Spin, "spin(n)\n"), "ensures result == 0",
                "that it always finishes is not proved"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = LoopKit.Verify(row.Source, cancellationToken);
                LoopFails(report, row.Function, row.Measure, LoopFailure.Shrink, row.Reason);
                if (row.Promise is string promise && row.PromiseReason is string reason)
                {
                    NotSure(report, row.Function, promise, reason);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task A_changed_value_without_an_invariant_leaves_the_promise_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn sum(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result <= 5050\n{\n    var total = 0\n    for i in 0..n {\n        total += i\n    }\n    return total\n}\n",
            cancellationToken);
        NotSure(report, "sum", "ensures result <= 5050", "a loop that has no invariant line");
    }

    [Test]
    private static Task Collection_loop_facts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("list changes", List_changes_are_followed),
                ("set facts", Set_facts_are_followed),
                ("index safety", An_index_inside_a_promise_must_be_in_range),
            ],
            cancellationToken);

    private static async Task List_changes_are_followed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn grow(xs: List<Int>) -> List<Int>\n    ensures result.length == xs.length + 1\n    ensures result[xs.length] == 7\n    ensures forall i in 0..xs.length: result[i] == xs[i]\n{\n    var ys = xs\n    mut ys.push(7)\n    return ys\n}\n\n"
            + "fn put(xs: List<Int>) -> List<Int>\n    requires xs.length > 2\n    ensures result[1] == 9 and result[0] == xs[0] and result.length == xs.length\n{\n    var ys = xs\n    mut ys.set(1, 9)\n    return ys\n}\n",
            cancellationToken);
        IsProved(report, "grow", "ensures result.length == xs.length + 1");
        IsProved(report, "grow", "ensures result[xs.length] == 7");
        IsProved(report, "grow", "ensures forall i in 0..xs.length: result[i] == xs[i]");
        IsProved(report, "put", "ensures result[1] == 9 and result[0] == xs[0] and result.length == xs.length");
        EveryProofPassesTheKernel(report);
    }

    private static async Task Set_facts_are_followed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn distinct(xs: List<Int>) -> Int\n    ensures result <= xs.length\n{\n    return Set(xs).length\n}\n\n"
            + "fn kept(xs: List<Int>) -> Bool\n    requires xs.length > 0\n    ensures result\n{\n    return Set(xs).contains(xs[0])\n}\n",
            cancellationToken);
        IsProved(report, "distinct", "ensures result <= xs.length");
        IsProved(report, "kept", "ensures result");
    }

    private static async Task An_index_inside_a_promise_must_be_in_range(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify("fn first(xs: List<Int>) -> Int\n    ensures result == xs[0]\n{\n    return 0\n}\n", cancellationToken);
        NotSure(report, "first", "ensures result == xs[0]", "the prover found a case it could not rule out");
    }

    [Test]
    private static async Task A_proof_with_a_bent_step_is_refused_by_the_kernel(CancellationToken cancellationToken)
    {
        VerificationReport report = LoopKit.Verify(await LoopKit.SampleAsync("largest", cancellationToken).ConfigureAwait(false), cancellationToken);
        ObligationResult kept = report.Results.First(static r => r.Obligation.Kind == ObligationKind.InvariantKept && r.Proved && r.Certificate!.Contains(" inst ", StringComparison.Ordinal));
        string[] lines = kept.Certificate!.Split('\n');
        int at = Array.FindIndex(lines, static l => l.Contains(" inst ", StringComparison.Ordinal));
        string line = lines[at];
        int start = line.IndexOf(" inst #", StringComparison.Ordinal) + " inst #".Length;
        int term = line.IndexOf(' ', start) + 1;
        int end = line.IndexOf(" : ", term, StringComparison.Ordinal);
        lines[at] = line[..term] + "(+ " + line[term..end] + " 1)" + line[end..];
        KernelResult bent = ProofKernel.Check(kept.Obligation.Goal.Text, [.. kept.Obligation.Assumptions.Select(static a => a.Text)], string.Join('\n', lines));
        Check.True(!bent.IsAccepted, "a changed instance no longer matches the line it claims");
    }
}
