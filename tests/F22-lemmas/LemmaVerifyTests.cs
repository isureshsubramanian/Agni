using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class LemmaVerifyTests
{
    private const string SameDouble =
        "lemma same_double(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    if n > 0 {\n        same_double(n - 1)\n    }\n}\n\n";

    private const string FastDouble =
        "fn fast_double(n: Int) -> Int\n    requires n >= 0 and n <= 1_000_000\n    ensures result == slow_double(n)\n{\n    same_double(n)\n    return n * 2\n}\n";

    [Test(Smoke = true)]
    private static Task Lemma_call_proof_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("callee requires", Callers_rely_on_proved_lemmas_with_met_requires),
                ("smaller recursive arguments", Induction_requires_a_smaller_lemma_call),
            ],
            cancellationToken);

    private static async Task Callers_rely_on_proved_lemmas_with_met_requires(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("proved lemma", static async rowToken =>
            {
                VerificationReport report = Verify(await SampleAsync("fast-equals-simple", rowToken).ConfigureAwait(false), rowToken);
                IsProved(report, "same_double", "ensures slow_double(n) == n * 2");
                Check.True(Decreases(report, "same_double").Proved, "decreases n is proved");
                IsProved(report, "fast_double", "ensures result == slow_double(n)");
                Check.True(Step(report, "fast_double", "lemma call same_double(n)").Proved, "the lemma call is proved");
                Check.True(report.Overflows.Single(static o => o.Function == "fast_double").Proved, "n * 2 cannot overflow");
            }),
            ("missing lemma call", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "fn fast_double(n: Int) -> Int\n    requires n >= 0 and n <= 1_000_000\n    ensures result == slow_double(n)\n{\n    return n * 2\n}\n", rowToken);
                Check.True(!Promise(report, "fast_double", "ensures result == slow_double(n)").Proved, "it needs the lemma");
            }),
            ("unproved lemma", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "lemma wrong(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 3\n    decreases n\n{\n    if n > 0 {\n        wrong(n - 1)\n    }\n}\n\n"
                    + "fn triple(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == slow_double(n)\n{\n    wrong(n)\n    return n * 3\n}\n",
                    rowToken);
                Check.True(!Promise(report, "wrong", "ensures slow_double(n) == n * 3").Proved, "the wrong lemma is not proved");
                NotSure(report, "triple", "ensures result == slow_double(n)", "relies on the lemma call wrong(n)");
                ProofStepVerdict step = Step(report, "triple", "lemma call wrong(n)");
                Check.True(!step.Proved, "the call of a wrong lemma is not sure");
                Check.Contains("the lemma wrong is not proved itself", step.Reason);
                Check.True(report.Promises.All(static p => !p.Reason.Contains("broken", StringComparison.OrdinalIgnoreCase) || p.Proved), "a lemma is never replayed, so nothing is Broken");
            }),
            ("Int item bounds in lemmas", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "lemma fits(xs: List<Int>)\n    requires xs.length > 0\n    ensures xs[0] <= 9223372036854775807\n{ }\n", rowToken);
                Check.True(!Promise(report, "fits", "ensures xs[0] <= 9223372036854775807").Proved, "the lemma uses mathematical integers");
            }),
            ("unproved lemma inside a loop", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "lemma wrong(i: Int)\n    requires i >= 0\n    ensures slow_double(i) == i * 3\n{}\n\n"
                    + "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        wrong(i)\n        i += 1\n    }\n    return i\n}\n\n"
                    + "fn caller(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    return count(n)\n}\n\n"
                    + "fn needs(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n * 3\n{\n    wrong(n)\n    return slow_double(n)\n}\n",
                    rowToken);
                NotSure(report, "wrong", "ensures slow_double(i) == i * 3", "at the end of the lemma wrong on line 11, column 7");
                Check.True(!Step(report, "count", "lemma call wrong(i)").Proved, "the call of the unproved lemma is not sure");
                Check.True(report.Loops.Where(static l => l.Function == "count").All(static l => l.Proved), "the invariant and decreases need nothing from the lemma");
                Check.True(report.Overflows.Single(static o => o.Function == "count").Proved, "i += 1 needs nothing from the lemma");
                IsProved(report, "count", "ensures result == n");
                IsProved(report, "caller", "ensures result == n");
                NotSure(report, "needs", "ensures result == n * 3", "relies on the lemma call wrong(n)");
            }),
            ("unmet requires", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\nfn f(n: Int) -> Bool\n    ensures result\n{\n    pos(n)\n    return n >= 1\n}\n",
                    rowToken);
                ProofStepVerdict step = Step(report, "f", "lemma call pos(n)");
                Check.True(!step.Proved, "the call is not sure");
                Check.Contains("'requires' is not shown at this call", step.Reason);
                NotSure(report, "f", "ensures result", "relies on the lemma call pos(n)");
            }),
            ("promise caller keeps root lemma call reason", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "fn guarded(x: Int) -> Int\n    requires x >= 0\n    ensures result == x\n{\n    return x\n}\n\n"
                    + "lemma bad_hint(x: Int)\n    requires x > 10\n    ensures guarded(x) >= 0\n{\n}\n\n"
                    + "fn use_it(x: Int) -> Int\n    requires x >= 0 and x <= 5\n{\n    bad_hint(x)\n    return guarded(x)\n}\n",
                    rowToken);
                PromiseVerdict req = Promise(report, "guarded", "requires x >= 0");
                Check.True(!req.Proved, "requires is not proved");
                Check.Contains("it relies on the lemma call bad_hint(x)", req.Reason);
                Check.DoesNotContain("called from a promise or through a function value", req.Reason);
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
    private static Task Lemma_step_verification_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plain arithmetic", A_lemma_with_an_empty_body_proves_plain_arithmetic),
                ("proof assertion", A_proof_assert_inside_a_lemma_is_a_proof_step),
                ("call in a test", A_lemma_call_in_a_test_is_checked_and_used),
                ("index in proof code", An_index_in_proof_code_never_gives_a_wrong_proof),
                ("range types in proof code", A_value_that_breaks_its_range_type_in_proof_code_never_gives_a_wrong_proof),
                ("numbers above 64 bits in proof code", A_number_above_64_bits_in_proof_code_never_gives_a_wrong_proof),
            ],
            cancellationToken);

    private static async Task An_index_in_proof_code_never_gives_a_wrong_proof(CancellationToken cancellationToken)
    {
        const string Any = "lemma any(n: Int)\n    ensures n == n\n{\n}\n\n";
        const string Text = "fn f(t: Text) -> Bool\n    ensures result\n{\n    ";
        const string List = "fn f(t: List<Int>) -> Bool\n    ensures result\n{\n    ";
        const string EmptyText = "\n    return t.length > 0\n}\n\nfn main() {\n    print(\"{f(\"\")}\")\n}\n";
        const string EmptyList = "\n    return t.length > 0\n}\n\nfn main() {\n    print(\"{f([])}\")\n}\n";
        var wrong = new List<string>();
        foreach ((string label, string source) in (ValueTuple<string, string>[])
        [
            ("a character in a lemma", "lemma some(t: Text)\n    ensures t.length > 0\n{\n    let first = t[0]\n}\n\n" + Text + "some(t)" + EmptyText),
            ("a part in a lemma", "lemma some(t: Text)\n    ensures t.length > 0\n{\n    let first = t[0..1]\n}\n\n" + Text + "some(t)" + EmptyText),
            ("an item in a lemma", "lemma some(t: List<Int>)\n    ensures t.length > 0\n{\n    let first = t[0]\n}\n\n" + List + "some(t)" + EmptyList),
            ("a slice in a lemma", "lemma some(t: List<Int>)\n    ensures t.length > 0\n{\n    let first = t[0..1]\n}\n\n" + List + "some(t)" + EmptyList),
            ("a character in a lemma argument", Any + Text + "any(t[0].length)" + EmptyText),
            ("an item in a lemma argument", Any + List + "any(t[0])" + EmptyList),
            ("a character in a calc", Text + "calc { t[0].length == t[0].length }" + EmptyText),
            ("a character in a function that a calc opens", "fn g(t: Text) -> Int {\n    return t[0].length\n}\n\n" + Text + "calc { g(t) == g(t) }" + EmptyText),
            ("an item in a function that a calc opens", "fn g(t: List<Int>) -> Int {\n    return t[0]\n}\n\n" + List + "calc { g(t) == g(t) }" + EmptyList),
            ("an item in a calc", List + "calc { t[0] == t[0] }" + EmptyList),
        ])
        {
            CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken, path: "f22.agni").ConfigureAwait(false);
            Check.Contains("f broke its promise ensures result", run.Result.StopMessage ?? label + ": finished");
            if (Promise(Verify(source, cancellationToken), "f", "ensures result").Proved)
            {
                wrong.Add(label + ": 'ensures result' is Proved, but running the program breaks it");
            }
        }

        Check.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    private static Task A_value_that_breaks_its_range_type_in_proof_code_never_gives_a_wrong_proof(CancellationToken cancellationToken)
    {
        const string Small = "type Small = Int where value >= 0 and value <= 10\n\nrecord Box {\n    s: Small\n}\n\n";
        const string One = "fn one(p: Small) -> Int\n    ensures result == p and result <= 10\n{\n    return p\n}\n\n";
        const string Field = "fn low(b: Box) -> Int\n    ensures result == b.s and result <= 10\n{\n    return b.s\n}\n\n";
        const string First = "lemma first(xs: List<Small>)\n    requires xs.length > 0\n    ensures xs[0] <= 10\n{}\n\n";
        const string Any = "lemma any(o: List<Small>?)\n    ensures match o {\n        Some(v) => v.length == 0 or v[0] <= 10\n        None => true\n    }\n{}\n\n";
        static string Claim(string step, bool fits) =>
            "fn f(n: Int) -> Int\n" + (fits ? "    requires n >= 0 and n <= 10\n" : string.Empty) + "    ensures result <= 10\n{\n    " + step + "\n    return n\n}\n\nfn main() {\n    print(\"{f(" + (fits ? "5" : "50") + ")}\")\n}\n";
        static string Lemma(string step, bool fits) =>
            "lemma low_n(n: Int)\n" + (fits ? "    requires n >= 0 and n <= 10\n" : string.Empty) + "    ensures n <= 10\n{\n    " + step + "\n}\n\n" + Claim("low_n(n)", fits);
        return NeverWrongAsync(
            [
                ("an argument in a calc", static fits => Small + One + Claim("calc { one(n) == n }", fits)),
                ("an argument in a lemma", static fits => Small + One + Lemma("assert one(n) == n", fits)),
                ("a record field in a lemma", static fits => Small + Field + Lemma("assert low(Box(s: n)) == n", fits)),
                ("a list item in a lemma", static fits => Small + First + Lemma("let xs: List<Small> = [n]\n    first(xs)", fits)),
                ("a list item in a lemma argument", static fits => Small + First + Claim("first([n])", fits)),
                ("a list inside an option in a lemma argument", static fits => Small + Any + Claim("any(Some([n]))", fits)),
            ],
            "f broke its promise ensures result",
            static report => Promise(report, "f", "ensures result <= 10").Proved,
            cancellationToken);
    }

    private static Task A_number_above_64_bits_in_proof_code_never_gives_a_wrong_proof(CancellationToken cancellationToken)
    {
        const string Cap = "record Box {\n    s: Int\n}\n\nfn cap(n: Int) -> Int\n    ensures result == n and n <= 9223372036854775807\n{\n    return n\n}\n\n";
        const string Field = "fn field(b: Box) -> Int\n    ensures result == b.s and b.s <= 9223372036854775807\n{\n    return b.s\n}\n\n";
        const string Option = "fn held(o: Int?) -> Int\n    ensures match o {\n        Some(v) => v <= 9223372036854775807\n        None => true\n    }\n{\n    return 1\n}\n\n";
        const string List = "fn first(xs: List<Int>) -> Int\n    requires xs.length > 0\n    ensures result == xs[0] and xs[0] <= 9223372036854775807\n{\n    return xs[0]\n}\n\n";
        const string Fits = "lemma fits(n: Int)\n    ensures n <= 9223372036854775807\n{\n    let b = cap(n)\n}\n\n";
        const string Again = "lemma again(n: Int)\n    ensures n <= 9223372036854775807\n{\n    fits(n)\n}\n\n";
        const string Items = "lemma items(xs: List<Int>)\n    requires xs.length > 0\n    ensures xs[0] <= 9223372036854775807\n{\n    assert first(xs) == xs[0]\n}\n\n";
        const string Made = "fn made(n: Int) -> List<Int>\n    ensures result.length == 1\n{\n    return [n]\n}\n\nfn boxed(n: Int) -> Held\n    ensures result.xs.length == 1\n{\n    return Held(xs: [n])\n}\n\nrecord Held {\n    xs: List<Int>\n}\n\n";
        const string Pure = "fn in_ten(x: Int) -> Bool {\n    return x >= 0 and x <= 10\n}\n\ntype Small = Int where in_ten(value)\n\nlemma square(k: Int)\n    ensures k * k >= 0\n{\n    let _ = Small.from(5)\n}\n\n";
        static string Claim(string step, bool fits) =>
            "fn f(n: Int) -> Int\n" + (fits ? "    requires n <= 1000\n" : string.Empty) + "    ensures result == n + 1\n{\n    " + step + "\n    return n + 1\n}\n\nfn main() {\n    print(\"{f(" + (fits ? "5" : "9223372036854775807") + ")}\")\n}\n";
        return NeverWrongAsync(
            [
                ("an argument in a calc", static fits => Cap + Claim("calc { cap(n + 1) == n + 1 }", fits)),
                ("a call inside a call", static fits => Cap + Claim("calc { cap(cap(n + 1)) == n + 1 }", fits)),
                ("a record field in a calc", static fits => Cap + Field + Claim("calc { field(Box(s: n + 1)) == n + 1 }", fits)),
                ("an option in a calc", static fits => Cap + Option + Claim("calc { held(Some(n + 1)) == held(Some(n + 1)) }", fits)),
                ("a list item in a calc", static fits => Cap + List + Claim("calc { first([n + 1]) == n + 1 }", fits)),
                ("a lemma argument", static fits => Cap + Fits + Claim("fits(n + 1)", fits)),
                ("a lemma argument passed on", static fits => Cap + Fits + Again + Claim("again(n + 1)", fits)),
                ("a list item in a lemma argument", static fits => Cap + List + Items + Claim("items([n + 1])", fits)),
                ("an item of a list that a function gives back", static fits => Cap + Made + Claim("calc { cap(made(n)[0]) == made(n)[0] }", fits)),
                ("an item of a list in a record that a function gives back", static fits => Cap + Made + Claim("calc { cap(boxed(n).xs[0]) == boxed(n).xs[0] }", fits)),
                ("a lemma of pure maths beside a range type whose rule calls a helper", static fits => Pure + Claim("square(n - 1)", fits)),
            ],
            "whole-number overflow in 9223372036854775807 + 1",
            static report => report.Overflows.Single(static o => o.Function == "f").Proved && report.ProofSteps.All(static s => s.Proved),
            cancellationToken);
    }

    private static async Task NeverWrongAsync(
        (string Label, Func<bool, string> Source)[] rows, string stop, Func<VerificationReport, bool> proved, CancellationToken cancellationToken)
    {
        var wrong = new List<string>();
        foreach ((string label, Func<bool, string> source) in rows)
        {
            CoreKit.Run run = await CoreKit.RunAsync(source(false), cancellationToken, path: "f22.agni").ConfigureAwait(false);
            Check.Contains(stop, run.Result.StopMessage ?? label + ": finished");
            if (proved(Verify(source(false), cancellationToken)))
            {
                wrong.Add(label + ": it is Proved, but running the program breaks it");
            }

            if (!proved(Verify(source(true), cancellationToken)))
            {
                wrong.Add(label + ": with a 'requires' that keeps the value in range it is no longer Proved");
            }
        }

        Check.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    private static async Task A_lemma_with_an_empty_body_proves_plain_arithmetic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma swap(a: Int, b: Int)\n    ensures a + b == b + a\n{\n}\n", cancellationToken);
        IsProved(report, "swap", "ensures a + b == b + a");
    }

    [Test(Smoke = true)]
    private static async Task Calc_steps_prove_chains_or_report_the_failed_position(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("proved equality chain", "fn spread(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 100 and b >= 0 and b <= 100\n    ensures result == 2 * a + 2 * b\n{\n"
                    + "    calc {\n        (a + b) * 2\n        == a * 2 + b * 2\n        == 2 * a + 2 * b\n    }\n    return (a + b) * 2\n}\n", static report =>
            {
                Check.True(Step(report, "spread", "step 1: (a + b) * 2 == a * 2 + b * 2").Proved, "step 1");
                Check.True(Step(report, "spread", "step 2: a * 2 + b * 2 == 2 * a + 2 * b").Proved, "step 2");
                IsProved(report, "spread", "ensures result == 2 * a + 2 * b");
            }),
            ("failed second step", "fn f(a: Int) -> Bool\n    requires a >= 0 and a <= 100\n    ensures result\n{\n    calc { a <= a + 1 <= a }\n    return a <= a\n}\n", static report =>
            {
                Check.True(Step(report, "f", "step 1: a <= a + 1").Proved, "step 1 is proved");
                ProofStepVerdict second = Step(report, "f", "step 2: a + 1 <= a");
                Check.True(!second.Proved, "step 2 is not sure");
                Check.Equal(2, second.Position, "position");
                Check.Equal(ProofStepKind.CalcStep, second.Kind, "kind");
            }),
            ("strict and loose comparisons", "fn f(a: Int, b: Int) -> Bool\n    requires a < b\n    ensures result\n{\n    calc { a < b <= b }\n    return a < b\n}\n", static report =>
            {
                IsProved(report, "f", "ensures result");
                Check.True(report.ProofSteps.All(static s => s.Proved), "both steps are proved");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Induction_requires_a_smaller_lemma_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("smaller call", "fn sum_to(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return n + sum_to(n - 1)\n}\n\n"
                    + "lemma grows(n: Int)\n    requires n >= 0\n    ensures sum_to(n) >= n\n    decreases n\n{\n    if n > 0 {\n        grows(n - 1)\n    }\n}\n", static report =>
            {
                IsProved(report, "grows", "ensures sum_to(n) >= n");
                Check.True(Decreases(report, "grows").Proved, "decreases n is proved");
                Check.True(Step(report, "grows", "lemma call grows(n - 1)").Proved, "the call on a smaller value is proved");
            }),
            ("missing decreases", SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n{\n    if n > 0 {\n        same(n - 1)\n    }\n}\n", static report =>
            {
                NotSure(report, "same", "ensures slow_double(n) == n * 2", "it calls itself and has no decreases line");
            }),
            ("non-shrinking call", SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    same(n)\n}\n", static report =>
            {
                Check.True(!Decreases(report, "same").Proved, "same(n) does not go down");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Unfinished_proofs_and_nonterminating_functions_are_not_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("proof hole", "lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    ??\n}\n\nfn f(n: Int) -> Bool\n    requires n >= 0\n    ensures result\n{\n    l(n)\n    return n * 2 == n + n\n}\n", static report =>
            {
                NotSure(report, "l", "ensures n * 2 == n + n", "the proof hole ?? on line 5, column 5");
                ProofStepVerdict hole = Step(report, "l", "hole ??");
                Check.Equal(ProofStepKind.Hole, hole.Kind, "kind");
                Check.True(!hole.Proved, "a hole is never proved");
                Check.True(!Step(report, "f", "lemma call l(n)").Proved, "a call of an unfinished lemma is not sure");
            }),
            ("function that may not finish", "fn bad(n: Int) -> Int {\n    return bad(n) + 1\n}\n\nlemma absurd(n: Int)\n    ensures bad(n) == bad(n) + 1\n{\n}\n\nfn f(n: Int) -> Int\n    ensures result == 5\n{\n    calc { bad(n) == bad(n) }\n    return 5\n}\n", static report =>
            {
                Check.True(!Promise(report, "absurd", "ensures bad(n) == bad(n) + 1").Proved, "the absurd lemma is not proved");
                Check.Contains("bad, which may not finish", Step(report, "f", "step 1").Reason);
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_proof_assert_inside_a_lemma_is_a_proof_step(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma l(a: Int)\n    requires a > 2\n    ensures a > 1\n{\n    assert a >= 3\n}\n", cancellationToken);
        Check.True(Step(report, "l", "a >= 3").Proved, "the assert step is proved");
        IsProved(report, "l", "ensures a > 1");
    }

    private static async Task A_lemma_call_in_a_test_is_checked_and_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\ntest \"t\" {\n    pos(3)\n    pos(0)\n}\n", cancellationToken);
        Check.True(Step(report, "test \"t\"", "lemma call pos(3)").Proved, "pos(3) is proved");
        Check.True(!Step(report, "test \"t\"", "lemma call pos(0)").Proved, "pos(0) breaks the requires");
    }
}
