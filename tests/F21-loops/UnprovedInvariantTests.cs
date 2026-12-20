using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Loops;

internal static class UnprovedInvariantTests
{
    private const string RecordInvariant = "        invariant forall l in late: l.due < today\n";

    private const string Overdue =
        "record Loan {\n    id: Int\n    due: Int\n}\n\n"
        + "fn overdue(loans: List<Loan>, today: Int) -> List<Loan>\n    ensures result.length <= loans.length\n{\n"
        + "    var late: List<Loan> = []\n    var i = 0\n    while i < loans.length\n        invariant 0 <= i and i <= loans.length\n        invariant late.length <= i\n"
        + RecordInvariant
        + "        decreases loans.length - i\n    {\n        if loans[i].due < today {\n            mut late.push(loans[i])\n        }\n        i += 1\n    }\n    return late\n}\n";

    private const string Leaning =
        "fn f(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result <= n\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
        + "        invariant t <= 7\n        invariant i <= n\n        invariant t == 5\n        decreases n - i\n    {\n        i += 1\n        t += 1\n    }\n    return i\n}\n";

    private const string Twice =
        "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == 2 * n\n{\n    var t = 0\n    var i = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant t == 2 * i + 1\n        decreases n - i\n    {\n        t += 2\n        i += 1\n    }\n    return t\n}\n";

    private const string Grid =
        "fn grid(n: Int) -> Int\n    requires n >= 0 and n <= 50\n    ensures result >= 0\n{\n    var total = 0\n    var i = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant total >= 0\n        invariant total == 7\n        decreases n - i\n    {\n"
        + "        var j = 0\n        while j < n\n            invariant 0 <= j and j <= n\n            invariant total >= 0\n            invariant total <= 7\n            decreases n - j\n        {\n"
        + "            total += 1\n            j += 1\n        }\n        i += 1\n    }\n    return total\n}\n";

    private const string Rows =
        "fn rows(n: Int) -> Int\n    requires n >= 0 and n <= 50\n    ensures result == n\n{\n    var i = 0\n    var seen = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        var j = 0\n        while j < 3\n            invariant 0 <= j and j <= 3\n"
        + "            invariant seen == 99\n            decreases 3 - j\n        {\n            seen += 1\n            j += 1\n        }\n        i += 1\n    }\n    return i\n}\n";

    private const string Calls =
        "fn half(x: Int) -> Int\n    requires x >= 0\n{\n    return x / 2\n}\n\n"
        + "fn needs_three(x: Int) -> Int\n    requires x == 3\n{\n    return x\n}\n\n"
        + "fn after(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
        + "        invariant 0 <= i and i <= n\n        invariant t == 3\n        decreases n - i\n    {\n        i += 1\n        t += 0\n    }\n    return half(i) + needs_three(t)\n}\n";

    private static string Relies(string invariant, string function) => "it relies on '" + invariant + "' in " + function + ", which is not proved";

    [Test(Smoke = true)]
    private static Task Retry_with_unproved_invariants(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("independent length promise", A_list_of_records_invariant_that_is_not_sure_leaves_the_length_promise_proved),
                ("retry without invariant", The_retry_gives_what_the_file_gives_without_the_unproved_invariant),
                ("dependent promise", A_promise_that_needs_the_unproved_invariant_stays_not_sure),
            ],
            cancellationToken);

    private static async Task A_list_of_records_invariant_that_is_not_sure_leaves_the_length_promise_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(Overdue, cancellationToken);
        LoopVerdict records = Loop(report, "overdue", "invariant forall l in late: l.due < today");
        Check.True(!records.Proved, "the invariant about record fields is still not sure");
        Check.Contains("fields of records inside a list", records.Reason);
        IsProved(report, "overdue", "ensures result.length <= loans.length");
        LoopProved(report, "overdue", "invariant late.length <= i");
        LoopProved(report, "overdue", "invariant 0 <= i and i <= loans.length");
        LoopProved(report, "overdue", "decreases loans.length - i");
        EveryProofPassesTheKernel(report);
    }

    private static async Task The_retry_gives_what_the_file_gives_without_the_unproved_invariant(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport with = LoopKit.Verify(Overdue, cancellationToken);
        VerificationReport without = LoopKit.Verify(Overdue.Replace(RecordInvariant, string.Empty, StringComparison.Ordinal), cancellationToken);
        foreach (PromiseVerdict promise in without.Promises)
        {
            Check.Equal(promise.Proved, Promise(with, promise.Function, promise.Promise.Text).Proved, "the verdict of '" + promise.Promise.Text + "'");
        }

        foreach (LoopVerdict loop in without.Loops)
        {
            Check.Equal(loop.Proved, Loop(with, loop.Function, loop.Promise.Text).Proved, "the verdict of '" + loop.Promise.Text + "'");
        }
    }

    private static async Task A_promise_that_needs_the_unproved_invariant_stays_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(Twice, cancellationToken);
        LoopFails(report, "twice", "invariant t == 2 * i + 1", LoopFailure.Start, "fails at the start");
        NotSure(report, "twice", "ensures result == 2 * n", Relies("invariant t == 2 * i + 1", "twice"));
        Check.Equal(Relies("invariant t == 2 * i + 1", "twice"), Promise(report, "twice", "ensures result == 2 * n").Reason, "the reason is the relies line alone");
        LoopProved(report, "twice", "invariant 0 <= i and i <= n");
        OverflowVerdict added = Overflows(report, "twice").First(static o => !o.Proved);
        Check.Equal(Relies("invariant t == 2 * i + 1", "twice"), added.Reason, "t += 2 is safe only with the invariant");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task An_invariant_that_leans_on_an_unproved_one_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(Leaning, cancellationToken);
        LoopFails(report, "f", "invariant t == 5", LoopFailure.Start, "fails at the start");
        LoopVerdict leaning = Loop(report, "f", "invariant t <= 7");
        Check.True(!leaning.Proved, "t <= 7 is kept only while t == 5, which is not proved");
        Check.Equal(LoopFailure.None, leaning.Failure, "it is not wrong by itself");
        Check.Equal(Relies("invariant t == 5", "f"), leaning.Reason, "the reason names the unproved invariant");
        LoopProved(report, "f", "invariant i <= n");
        IsProved(report, "f", "ensures result <= n");
        Check.True(Overflows(report, "f").Any(static o => !o.Proved && o.Reason.Contains("it relies on 'invariant t == 5'", StringComparison.Ordinal)), "t += 1 is not proved safe");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task A_false_invariant_makes_nothing_wrongly_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source =
            "fn five(n: Int) -> Int\n    requires n >= 0 and n <= 6\n    ensures result == 5\n{\n    var total = 0\n    var i = 0\n    while i < n\n"
            + "        invariant 0 <= i and i <= n\n        invariant total == 5\n        decreases n - i\n    {\n        total += 1\n        i += 1\n    }\n    return total\n}\n";
        CoreProgram program = Lower(Source);
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        Check.True(!Loop(report, "five", "invariant total == 5").Proved, "the false invariant is not proved");
        NotSure(report, "five", "ensures result == 5", Relies("invariant total == 5", "five"));
        CoreRunResult run = await CoreInterpreter.CallAsync(program, "five", [2L], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Contains("promise invariant", run.StopMessage ?? string.Empty);
    }

    [Test]
    private static async Task Nested_loops_keep_unproved_invariants_separate(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("unproved outer invariant", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = LoopKit.Verify(Grid, rowToken);
                Check.True(!Loop(report, "grid", "invariant total == 7").Proved, "the outer invariant is not proved");
                LoopVerdict inner = Loop(report, "grid", "invariant total <= 7");
                Check.True(!inner.Proved, "the inner invariant holds only while the outer one does");
                Check.Equal(Relies("invariant total == 7", "grid"), inner.Reason, "named");
                IsProved(report, "grid", "ensures result >= 0");
                LoopProved(report, "grid", "decreases n - j");
                Check.Equal(2, report.Loops.Count(static l => l.Promise.Text == "invariant total >= 0" && l.Proved), "both total >= 0 lines are proved");
                EveryProofPassesTheKernel(report);
            }),
            ("unproved inner invariant", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = LoopKit.Verify(Rows, rowToken);
                LoopFails(report, "rows", "invariant seen == 99", LoopFailure.Start, "fails at the start");
                IsProved(report, "rows", "ensures result == n");
                LoopProved(report, "rows", "invariant 0 <= i and i <= n");
                LoopProved(report, "rows", "invariant 0 <= j and j <= 3");
                Check.True(Overflows(report, "rows").Any(static o => !o.Proved && o.Reason.Contains("it relies on 'invariant seen == 99'", StringComparison.Ordinal)), "seen += 1 needs the invariant");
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

    [Test]
    private static async Task A_check_after_the_loop_is_proved_unless_it_needs_the_unproved_invariant(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(Calls, cancellationToken);
        Check.True(!Loop(report, "after", "invariant t == 3").Proved, "t == 3 is not proved");
        IsProved(report, "half", "requires x >= 0");
        NotSure(report, "needs_three", "requires x == 3", Relies("invariant t == 3", "after"));
        Check.Equal(Relies("invariant t == 3", "after"), Promise(report, "needs_three", "requires x == 3").Reason, "the reason is the relies line alone");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task All_proved_still_fails_while_the_invariant_is_not_sure(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f21-unproved-invariant");
        await kit.WriteAsync("loans.agni", Overdue + "\nfn main() {\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "loans.agni").ConfigureAwait(false);
        Check.Equal(0, plain.ExitCode, "a not sure invariant does not fail plain verify. " + plain.Error);
        Check.Contains("Proved    overdue  ensures result.length <= loans.length\n", plain.Output);
        Check.Contains("not sure  overdue  invariant forall l in late: l.due < today\n", plain.Output);
        ProcessResult strict = await kit.AgniAsync(cancellationToken, "verify", "loans.agni", "--all-proved").ConfigureAwait(false);
        Check.True(strict.ExitCode != 0, "--all-proved fails");
        Check.Contains("Not everything is Proved, so --all-proved fails.", strict.Output + strict.Error);
        Check.Contains("not sure  overdue  invariant forall l in late: l.due < today\n", strict.Output);
    }

    [Test(FullGate = true)]
    private static async Task Nothing_proved_with_unproved_invariants_left_out_is_broken_when_run_without_them(CancellationToken cancellationToken)
    {
        var random = new Random(321);
        string[] shapes = ["total <= i * {0}", "total >= i * {0}", "total == i * {0}", "total <= {0}", "total >= {0}", "total == {0}", "total <= i + {0}"];
        int retried = 0;
        const int Programs = 30;
        for (int n = 0; n < Programs; n++)
        {
            int step = random.Next(1, 4);
            string first = string.Format(CultureInfo.InvariantCulture, shapes[random.Next(shapes.Length)], random.Next(0, 4));
            string second = string.Format(CultureInfo.InvariantCulture, shapes[random.Next(shapes.Length)], random.Next(4, 8));
            string ensures = "result " + new[] { "<=", ">=", "==" }[random.Next(3)] + " n * " + random.Next(1, 4).ToString(CultureInfo.InvariantCulture);
            string Source(IEnumerable<string> invariants) =>
                "fn f(n: Int) -> Int\n    requires n >= 0 and n <= 6\n"
                + $"    ensures {ensures}\n"
                + "{\n    var total = 0\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n"
                + string.Concat(invariants.Select(static v => "        invariant " + v + "\n"))
                + "        decreases n - i\n    {\n"
                + $"        total += {step.ToString(CultureInfo.InvariantCulture)}\n"
                + "        i += 1\n    }\n    return total\n}\n";
            string source = Source([first, second]);
            VerificationReport report = Verifier.Verify(Lower(source), cancellationToken);
            var proved = report.Loops.Where(static l => l.Promise.IsInvariant && l.Proved).Select(static l => l.Promise.Text["invariant ".Length..]).ToHashSet(StringComparer.Ordinal);
            bool ensuresProved = report.Promises.Single(static p => p.Promise.Kind == CorePromiseKind.Ensures).Proved;
            if (proved.Contains(first) && proved.Contains(second))
            {
                continue;
            }

            retried++;
            CoreProgram kept = Lower(Source(new[] { first, second }.Where(proved.Contains)));
            for (long input = 0; input <= 6; input++)
            {
                CoreRunResult run = await CoreInterpreter.CallAsync(kept, "f", [input], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
                string stop = run.StopMessage ?? string.Empty;
                Check.True(!stop.Contains("promise invariant", StringComparison.Ordinal), $"a Proved invariant stops f({input}): {stop}\n{source}");
                Check.True(!(ensuresProved && stop.Contains("promise ensures", StringComparison.Ordinal)), $"the ensures line is proved, but f({input}) stops: {stop}\n{source}");
            }

            EveryProofPassesTheKernel(report);
        }

        Check.True(retried >= 5, $"some of the random loops have an unproved invariant ({retried} of {Programs})");
    }
}
