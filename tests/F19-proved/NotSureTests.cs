using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class NotSureTests
{
    [Test(Smoke = true)]
    private static Task Unproved_promise_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("wrong promise", A_wrong_promise_is_never_proved),
                ("unbounded arithmetic", Arithmetic_with_unbounded_operands_keeps_its_overflow_check),
                ("loops and recursion", Loops_and_recursion_leave_promises_not_sure),
                ("unsupported values", Unsupported_values_leave_promises_not_sure),
                ("reason details", Not_sure_reasons_name_the_actual_source),
                ("a lost check", A_check_the_prover_loses_is_never_silent),
                ("no caller", A_requires_with_no_call_in_the_file_is_not_judged),
            ],
            cancellationToken);

    private static async Task A_wrong_promise_is_never_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn less(amount: Int) -> Int\n    requires amount > 0 and amount < 100\n    ensures result > amount\n    ensures result >= 0\n{\n    return amount - 1\n}\n",
            cancellationToken);
        NotSure(report, "less", "ensures result > amount", "the prover found a case it could not rule out");
        IsProved(report, "less", "ensures result >= 0");
    }

    private static async Task Arithmetic_with_unbounded_operands_keeps_its_overflow_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Function, string CountMessage, string VerdictMessage,
            string? ProvedPromise, string? Reason, int? ProvedSafeCount, bool Replay)[] cases =
        [
            ("unbounded product",
                "fn area(w: Int, h: Int) -> Int\n    requires w >= 0 and h >= 0\n    ensures result >= 0\n{\n    return w * h\n}\n",
                "area", "one multiplication", "w * h is not proved to fit", "ensures result >= 0",
                "non-linear arithmetic", null, true),
            ("unbounded sum",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n",
                "add", "one addition", "a + b may overflow", null, null, 0, false),
            ("division after equality of lists containing maps",
                "fn divide(a: List<Map<Text, Int>>, b: List<Map<Text, Int>>, d: Int) -> Int {\n    if a == b {\n        return 100 / d\n    }\n    return 0\n}\n",
                "divide", "one divisor check", "the divisor may be zero", null,
                "that the divisor is never 0 is not proved", null, false),
            ("partially bounded product",
                "fn scale(q: Int, p: Int) -> Int\n    requires q >= 0 and q <= 1000 and p >= 0\n{\n    return q * p\n}\n",
                "scale", "one multiplication", "q * p may overflow when p is large", null,
                "non-linear arithmetic", null, false),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = Verify(row.Source, cancellationToken);
                if (row.ProvedPromise is string promise)
                {
                    IsProved(report, row.Function, promise);
                }

                IReadOnlyList<OverflowVerdict> overflows = Overflows(report, row.Function);
                Check.Equal(1, overflows.Count, row.CountMessage);
                Check.True(!overflows[0].Proved, row.VerdictMessage);
                if (row.Reason is string reason)
                {
                    Check.Contains(reason, overflows[0].Reason);
                }

                if (row.ProvedSafeCount is int provedSafeCount)
                {
                    Check.Equal(provedSafeCount, report.ProvedSafe.Count, "no check is left out");
                }

                if (row.Replay)
                {
                    EveryProofPassesTheKernel(report);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Loops_and_recursion_leave_promises_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("no invariant",
                    "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var left = n\n    var i = 0\n    while left > 0 {\n        left -= 1\n        i += 1\n    }\n    return i\n}\n",
                    [
                        new("count", "ensures result == n", "a loop that has no invariant line")
                    ]),
                new("loop that changes nothing the call uses",
                    "fn pick(xs: List<Int>) -> Int\n    ensures result >= 0\n{\n    return 5\n}\n\nfn need_small(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    return n\n}\n\nfn main() {\n    let xs = [1, 2, 3]\n    for x in xs {\n        print(\"{x}\")\n    }\n    let total = pick(xs)\n    print(\"{need_small(total)}\")\n}\n",
                    [
                        new("need_small", "requires n >= 0 and n <= 100", "it depends on what pick returns, which has no known upper limit: no promise of pick gives one")
                    ]),
                new("loop that shares only a length with the line",
                    "fn pick(xs: List<Int>) -> Int\n    ensures result >= 0 and result <= xs.length\n{\n    return 0\n}\n\nfn need_small(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    return n\n}\n\nfn g(xs: List<Int>) -> Int {\n    for x in xs {\n        print(\"{x}\")\n    }\n    return need_small(pick(xs))\n}\n",
                    [
                        new("need_small", "requires n >= 0 and n <= 100", "the prover found a case it could not rule out")
                    ]),
                new("loop total limited through a promise that is not an equality",
                    "fn cap(x: Int) -> Int\n    ensures result <= x\n{\n    return x\n}\n\nfn need_small(n: Int) -> Int\n    requires n <= 100\n{\n    return n\n}\n\nfn g(xs: List<Int>) -> Int {\n    var total = 0\n    for x in xs {\n        total = total + 1\n    }\n    return need_small(cap(total))\n}\n",
                    [
                        new("need_small", "requires n <= 100", "it depends on a value changed inside a loop that has no invariant line")
                    ]),
                new("helper with a range-typed parameter in a promise",
                    "type Amount = Int where value >= 0 and value <= 1000\n\nfn half(x: Amount) -> Int\n{\n    return x / 2\n}\n\nfn work(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == half(n)\n{\n    return n / 2\n}\n",
                    [
                        new("work", "ensures result == half(n)", "it depends on a promise that calls a function with its own promises")
                    ]),
                new("loop without decreases",
                    "fn wait(n: Int) -> Int\n    ensures result == 0\n{\n    var i = n\n    while i > 0 {\n        i -= 1\n    }\n    return 0\n}\n",
                    [
                        new("wait", "ensures result == 0", "that it always finishes is not proved")
                    ]),
                new("recursion without decreases",
                    "fn forever(n: Int) -> Int\n    ensures result == 1\n{\n    return forever(n)\n}\n\nfn factorial(n: Int) -> Int\n    requires n >= 0 and n <= 20\n    ensures result >= 1\n{\n    if n == 0 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n",
                    [
                        new("forever", "ensures result == 1", "it calls itself and has no decreases line"),
                        new("factorial", "ensures result >= 1", "it calls itself and has no decreases line")
                    ]),
            ],
            cancellationToken);
    }

    private static async Task Unsupported_values_leave_promises_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("float and text",
                    "fn half(x: Float) -> Float\n    ensures result == x / 2.0\n{\n    return x / 2.0\n}\n\nfn hello(n: Int) -> Text\n    ensures result.length < 30\n{\n    return \"hello {n}\"\n}\n",
                    [
                        new("half", "ensures result == x / 2.0", "how much a decimal result was rounded"),
                        new("hello", "ensures result.length < 30", "decimals or text outside the prover's arithmetic model")
                    ]),
                new("text printed before a call is not blamed for its requires",
                    "fn take(xs: List<Int>)\n    requires xs.length < 1000\n{\n    print(\"{xs.length}\")\n}\n\nfn grow(mut xs: List<Int>) {\n    if xs.length < 5 {\n        mut xs.push(1)\n    }\n}\n\nfn main() {\n    var xs: List<Int> = []\n    print(\"{xs}\")\n    grow(mut xs)\n    take(xs)\n}\n",
                    [
                        new("take", "requires xs.length < 1000", "the call on line 17, column 5 in main: the prover found a case it could not rule out")
                    ]),
                new("map",
                    "fn size(m: Map<Text, Int>) -> Int\n    ensures result >= 0\n{\n    return m.length\n}\n",
                    [
                        new("size", "ensures result >= 0", "it depends on maps")
                    ]),
                new("equality of lists containing maps with text keys",
                    "fn same(a: List<Map<Text, Int>>, b: List<Map<Text, Int>>) -> Bool\n    requires a == b\n    ensures result\n{\n    return a == b\n}\n",
                    [
                        new("same", "ensures result", "it depends on a construct the prover does not model yet")
                    ]),
                new("foreign result",
                    "foreign \"System.Math\" {\n    fn Abs(number: Int) -> Int\n}\n\nfn size(x: Int) -> Int\n    requires x > -100 and x < 100\n    ensures result >= 0\n{\n    return Abs(x)\n}\n",
                    [
                        new("size", "ensures result >= 0", "no promise of .NET is trusted")
                    ]),
            ],
            cancellationToken);
    }

    private static async Task A_check_the_prover_loses_is_never_silent(CancellationToken cancellationToken)
    {
        const string Source = """
            foreign "System.Math" {
                fn BigMul(a: Int, b: Int) -> Result<Int, ForeignError>
            }

            type Share = Int where value >= 1 and value <= 100

            keeper Till {
                var money: Int

                invariant money >= 0
            }

            fn after(n: Int) -> Int
                requires n >= 0
                ensures result >= 0
            {
                if n > 100 {
                    return 50
                }
                return n + 1
            }

            fn work(xs: List<Int>, t: Text, n: Int, people: Share) -> Int
                requires xs.length > 3 and t.length > 2
                requires n >= 1 and n <= 100
            {
                let first: Share = n
                let maybe: Int? = Some(3)
                assert first > 0
                let till = Till(money: n)
                with till {
                    till.money = n + 1
                }
                var i = 0
                while i < 5
                    invariant i <= 5
                    decreases 5 - i
                {
                    i += 1
                }
                print("{t[0..1]} {xs[1..2].length} {xs[0]} {maybe.unwrap()} {100 / people} {i}")
                print(match BigMul(3, 4) {
                    Ok(_) => "good"
                    Err(_) => "bad"
                })
                return after(20)
            }

            fn main() {
                print("{work([1, 2, 3, 4], "abc", 7, 5)}")
            }
            """;
        Agni.Core.CoreProgram program = Agni.Tests.Functions.CoreKit.Lower(Source, "lost.agni");
        ObligationSet set = ObligationGenerator.Generate(program);
        VerificationReport Prove(ObligationSet some) => Verifier.ProveAll(program, some, Agni.Prover.AutoProver.DefaultStepBudget, cancellationToken);
        VerificationReport whole = await Task.Run(() => Prove(set), cancellationToken).ConfigureAwait(false);
        Check.True(whole.AllProved, "the whole program is Proved: " + string.Join("; ", whole.Results.Where(static r => !r.Proved).Select(static r => r.Reason)));
        var sites = set.Obligations.Where(static o => o.Operation is not { IsLoopIncrement: true })
            .GroupBy(static o => (object?)o.Check ?? (object?)o.DotNetCall ?? (object?)o.Operation ?? o.Helper ?? string.Empty).ToList();
        Check.True(sites.Count >= 14, "the program has a check of each kind: " + sites.Count);
        foreach (var site in sites)
        {
            VerificationReport less = await Task.Run(() => Prove(set with { Obligations = [.. set.Obligations.Where(o => !site.Contains(o))] }), cancellationToken).ConfigureAwait(false);
            Check.True(!less.AllProved, "losing " + site.First().Kind + " at " + site.First().Span + " is reported");
        }

        foreach (string name in new[] { "after", "work" })
        {
            ObligationSet without = set with
            {
                Functions = [.. set.Functions.Where(f => f.Name != name)],
                Obligations = [.. set.Obligations.Where(o => o.Function != name)],
            };
            VerificationReport less = await Task.Run(() => Prove(without), cancellationToken).ConfigureAwait(false);
            Check.True(less.Overflows.Any(o => o.Function == name && !o.Proved), "losing the function " + name + " is reported");
        }
    }

    [Test]
    private static async Task A_simple_bit_mask_promise_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn low(x: Int) -> Int\n    ensures result >= 0\n{\n    return x & 255\n}\n", cancellationToken);
        Check.True(Promise(report, "low", "ensures result >= 0").Proved, "x & 255 is never negative");
    }

    private static async Task Not_sure_reasons_name_the_actual_source(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string PromiseText = "ensures result >= 0";
        (string Label, string Source, string Function, string Reason, string UnrelatedReason, bool UniquePromise, string Message)[] cases =
        [
            ("record field in a list",
                "record Item {\n    name: Text\n    quantity: Int\n}\n\nfn first(items: List<Item>) -> Int\n    requires items.length > 0\n    ensures result >= 0\n{\n    return items[0].quantity\n}\n",
                "first", "it depends on fields of records inside a list or set", "maps", true, "no map is named"),
            ("function value result",
                "fn apply_once(f: fn(Int) -> Int, x: Int) -> Int\n    ensures result >= 0\n{\n    return f(x)\n}\n",
                "apply_once", "a call through a function value returns", "decimals or text", false, "the reason is not about decimals or text:\n"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = Verify(row.Source, cancellationToken);
                NotSure(report, row.Function, PromiseText, row.Reason);
                PromiseVerdict verdict = row.UniquePromise
                    ? report.Promises.Single(p => p.Function == row.Function && p.Promise.Text == PromiseText)
                    : Promise(report, row.Function, PromiseText);
                string message = row.UniquePromise ? row.Message : row.Message + verdict.Reason;
                Check.True(!verdict.Reason.Contains(row.UnrelatedReason, StringComparison.Ordinal), message);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_requires_with_no_call_in_the_file_is_not_judged(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn pay(n: Int) -> Int\n    requires n > 0\n{\n    return n\n}\n", cancellationToken);
        NotSure(report, "pay", "requires n > 0", "nothing in this file calls");
    }
}
