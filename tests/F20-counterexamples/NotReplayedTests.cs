using System.Numerics;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class NotReplayedTests
{
    [Test(Smoke = true)]
    private static Task Unconfirmed_candidate_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("finishes at runtime", A_candidate_that_finishes_when_run_stays_not_sure),
                ("only inputs that ran are listed", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        fn bump(n: Int) -> Int
                            requires n >= 0 and n <= 2
                            ensures result >= n
                        { return n + 1 }

                        fn use_bump(n: Int) -> Int
                            requires n >= 0 and n <= 2
                            ensures result > n
                        { return bump(n) }
                        """, token).ConfigureAwait(false);
                    NotSure(report, "use_bump", "ensures result > n",
                        "a search also ran use_bump with (n = 0), (n = 1), (n = 2) and did not confirm a break");
                }),
                ("a Result without a value in Ok", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        type Code = Int where value >= 1 and value <= 10
                        fn inspect(r: Result<Nothing, List<Code>>) -> Int
                            requires match r {
                                Ok() => false
                                Err(xs) => xs.length == 2000
                            }
                            ensures result == 1
                        { return 0 }
                        """, token).ConfigureAwait(false);
                    NotSure(report, "inspect", "ensures result == 1", "Agni builds at most 1,000 items for a case");
                }),
                ("number next to a literal in a call argument", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        fn bump(n: Int, marker: Int) -> Int
                            requires n >= 0 and n <= 20000
                            ensures result >= n
                        {
                            if n - 1 == marker {
                                return n
                            }
                            return n + 1
                        }

                        fn use_bump(n: Int) -> Int
                            requires n >= 0 and n <= 20000
                            ensures result > n
                        { return bump(n, 12003) }
                        """, token).ConfigureAwait(false);
                    IsBroken(report, "use_bump", "ensures result > n", "n = 12004");
                }),
                ("number next to a literal in an inherited promise", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        interface Meter {
                            fn read(n: Int) -> Int
                                requires n >= 0 and n <= 20000
                                ensures result > n or n == 12003
                        }

                        fn bump(n: Int) -> Int
                            requires n >= 0 and n <= 20000
                            ensures result >= n
                        {
                            if n == 12002 {
                                return n
                            }
                            return n + 1
                        }

                        record Gauge: Meter {
                            fn read(n: Int) -> Int { return bump(n) }
                        }
                        """, token).ConfigureAwait(false);
                    IsBroken(report, "Gauge.read", "ensures result > n or n == 12003 (from Meter)", "gauge = Gauge, n = 12002");
                }),
                ("function values run unless they reach .NET", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        foreign "System.Math" { fn Abs(number: Int) -> Int }
                        record Op { run: fn(Int) -> Int }
                        fn low(x: Int) -> Int { return x & 7 }
                        fn size(x: Int) -> Int { return Abs(x) }
                        fn apply(f: fn(Int) -> Int, x: Int) -> Int { return f(x) }
                        fn maker() -> fn(Int) -> Int { return size }

                        fn passed(n: Int) -> Int
                            ensures result != 6
                        { return apply(fn(x: Int) -> Int { x & 7 }, n) }

                        fn field(n: Int) -> Int
                            ensures result != 6
                        {
                            let op = Op(run: low)
                            let f = op.run
                            return f(n)
                        }

                        fn passed_out(n: Int) -> Int
                            ensures result != 6
                        { return apply(fn(x: Int) -> Int { Abs(x) }, n) }

                        fn field_out(n: Int) -> Int
                            ensures result != 6
                        {
                            let op = Op(run: size)
                            let f = op.run
                            return f(n)
                        }

                        fn made_out(n: Int) -> Int
                            ensures result != 6
                        {
                            let f = maker()
                            return f(n)
                        }
                        """, token).ConfigureAwait(false);
                    IsBroken(report, "passed", "ensures result != 6", "n = -2");
                    IsBroken(report, "field", "ensures result != 6", "n = -2");
                    NotSure(report, "passed_out", "ensures result != 6", "the candidate inputs were not run, because the function calls .NET");
                    NotSure(report, "field_out", "ensures result != 6", "the candidate inputs were not run, because the function calls .NET");
                    NotSure(report, "made_out", "ensures result != 6", "the candidate inputs were not run, because the function calls .NET");
                }),
                ("unused foreign function value", static async token =>
                {
                    VerificationReport report = await VerifyAsync("""
                        foreign "System.Math" { fn Abs(number: Int) -> Int }
                        fn example(n: Int) -> Int
                            ensures result != 6
                        {
                            let unused = fn(x: Int) -> Int { Abs(x) }
                            let pure = fn(x: Int) -> Int { x & 7 }
                            let alias = pure
                            return alias(n)
                        }
                        """, token).ConfigureAwait(false);
                    IsBroken(report, "example", "ensures result != 6", "n = -2");
                }),
                ("unconfirmed function", Unconfirmed_function_candidates_stay_not_sure),
                ("invalid range", A_candidate_that_breaks_a_range_rule_is_not_reported),
                ("safe product", A_product_that_cannot_overflow_gets_no_candidate),
                ("text replay", An_unconstrained_text_input_is_replayed),
                ("true promises", Promises_that_hold_are_never_broken),
            ],
            cancellationToken);

    private static async Task A_candidate_that_finishes_when_run_stays_not_sure(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn bump(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result >= n\n{\n    return n + 1\n}\n\nfn use_bump(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result > n\n{\n    return bump(n)\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "use_bump", "ensures result > n", "the candidate inputs n = 0 were run and it finished without breaking it, so it is not reported as broken");
    }

    private static async Task Unconfirmed_function_candidates_stay_not_sure(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Reason)[] cases =
        [
            ("candidate in a loop",
                "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var left = n\n    var i = 0\n    while left > 0 {\n        left -= 1\n        i += 1\n    }\n    return i\n}\n",
                "count", "ensures result == n", "say what stays true with 'invariant'; the candidate inputs n = 1 were run and it finished without breaking it"),
            ("foreign call",
                "foreign \"System.Math\" {\n    fn Abs(number: Int) -> Int\n}\n\nfn size(x: Int) -> Int\n    requires x > -100 and x < 100\n    ensures result >= 0\n{\n    return Abs(x)\n}\n",
                "size", "ensures result >= 0", "the candidate inputs were not run, because the function calls .NET"),
            ("callee promise holds",
                "fn pick(n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result >= 0\n{\n    return n\n}\n\nfn wrap(n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result <= 10\n{\n    return pick(n)\n}\n",
                "wrap", "ensures result <= 10", "were run and it finished without breaking it"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                NotSure(report, row.Function, row.Promise, row.Reason);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_candidate_that_breaks_a_range_rule_is_not_reported(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn ok(n: Int) -> Bool {\n    if n >= 1 {\n        return true\n    }\n    return false\n}\n\ntype Quantity = Int where ok(value)\n\nfn units(q: Quantity) -> Int\n    ensures result >= 1\n{\n    return q\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "units", "ensures result >= 1", "the candidate input q = 0 breaks the rule of Quantity (ok(value)), so no caller can pass it");
        VerificationReport plain = await VerifyAsync(
            "type Quantity = Int where value >= 1\n\nfn units(q: Quantity) -> Int\n    ensures result >= 1\n{\n    return q\n}\n",
            cancellationToken).ConfigureAwait(false);
        Check.True(ProvedKit.Promise(plain, "units", "ensures result >= 1").Proved, "a rule the prover can read is assumed inside the function (D-258)");
    }

    private static async Task A_product_that_cannot_overflow_gets_no_candidate(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            await ProvedKit.SampleAsync("total", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        IReadOnlyList<OverflowVerdict> overflows = ProvedKit.Overflows(report, "total_cents");
        Check.True(overflows[0].Proved, "the product of two bounded values is Proved (D-298): " + overflows[0].Reason);
    }

    private static async Task An_unconstrained_text_input_is_replayed(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn shout(word: Text, n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result > n\n{\n    print(word)\n    return n\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "shout", "ensures result > n", "word = \"\", n = 0");
    }

    private static async Task Promises_that_hold_are_never_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            await ProvedKit.SampleAsync("shop", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        Check.True(report.Promises.All(static p => p.Proved), "every promise of the shop sample is still Proved");
    }

    [Test]
    private static Task Model_finder_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nearest zero", The_model_finder_picks_the_value_nearest_zero_within_the_bounds),
                ("no whole-number solution", The_model_finder_gives_nothing_for_facts_no_whole_number_meets),
                ("decimal candidates in order", Decimal_candidates_are_tried_nearest_zero_first_and_agree_with_their_values),
                ("text from code points", Text_candidates_are_built_from_a_length_and_code_points),
            ],
            cancellationToken);

    private static async Task The_model_finder_picks_the_value_nearest_zero_within_the_bounds(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Term amount = Term.Name("amount_1");
        Formula[] literals =
        [
            Formula.Below(Term.Number(1_000_000), amount),
            Formula.AtMost(amount, Term.Number(5_000_000)),
            Formula.Name("p_ready_2"),
        ];
        CandidateSearch search = ModelFinder.Find(literals, ["amount_1"]);
        Check.True(search.Found is not null, "a candidate is found: " + search.Reason);
        Check.Equal(new BigInteger(1_000_001), search.Found!.Numbers["amount_1"], "the boundary that breaks");
        Check.True(search.Found.Truths["p_ready_2"], "a true name stays true");
    }

    private static async Task The_model_finder_gives_nothing_for_facts_no_whole_number_meets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Term n = Term.Name("n_1");
        Term twice = Term.Multiply(Term.Number(2), n);
        Formula[] literals = [Formula.Equal(twice, Term.Number(7))];
        CandidateSearch search = ModelFinder.Find(literals, ["n_1"]);
        Check.True(search.Found is null, "2 * n = 7 has no whole-number answer");
        Check.Equal(ModelFinder.NoValues, search.Reason, "reason");
    }

    private static async Task Decimal_candidates_are_tried_nearest_zero_first_and_agree_with_their_values(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<double> order = SearchValues.Floats;
        Check.Equal("0 -0 1 -1", string.Join(" ", order.Take(4).Select(static d => BitConverter.DoubleToInt64Bits(d) == long.MinValue ? "-0" : d.ToString(System.Globalization.CultureInfo.InvariantCulture))), "zeros and ones first");
        Check.True(double.IsPositiveInfinity(order[^3]) && double.IsNegativeInfinity(order[^2]) && double.IsNaN(order[^1]), "infinities and NaN last");
        Check.Equal(order.Count - 3, SearchValues.FloatsWith([]).Count(double.IsFinite), "only finite values before the special ones");
        IReadOnlyList<double> written = SearchValues.FloatsWith([10.0]);
        Check.True(written.Contains(10.0) && written.Contains(Math.BitIncrement(10.0)) && double.IsNaN(written[^1]), "a written decimal and its neighbours come before NaN");

        Term x = Term.Name("x_1");
        Term value = Term.Apply("fval", [x]);
        Formula[] literals =
        [
            Formula.AtMost(Term.Number(long.MinValue), x),
            Formula.AtMost(x, Term.Number(long.MaxValue)),
            Formula.Below(Term.Number(System.Numerics.BigInteger.One << 1074), value),
            Formula.Below(Term.Number(9218868437227405312), x),
        ];
        CandidateSearch nan = ModelFinder.Find(literals[..2].Append(literals[3]).ToArray(), [], ["x_1"]);
        Check.True(nan.Found is not null, "a NaN pattern is found: " + nan.Reason);
        Check.True(double.IsNaN(BitConverter.Int64BitsToDouble((long)nan.Found!.Numbers["x_1"])), "the pattern above +Infinity is NaN");
        CandidateSearch above = ModelFinder.Find(literals[..3], [], ["x_1"]);
        Check.True(above.Found is not null, "a decimal above 1.0 is found: " + above.Reason);
        Check.Equal(2.0, BitConverter.Int64BitsToDouble((long)above.Found!.Numbers["x_1"]), "the nearest decimal above 1.0 in the order");
        Check.Equal(above.Found.Numbers["(fval x_1)"], (System.Numerics.BigInteger.One << 1075), "the value of the pattern agrees with the pattern");
    }

    private static async Task Text_candidates_are_built_from_a_length_and_code_points(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Term t = Term.Name("t_1");
        Formula[] literals =
        [
            Formula.AtMost(Term.Number(0), t),
            Formula.Equal(Term.Apply("tlen", [t]), Term.Number(3)),
            Formula.Equal(Term.Apply("tat", [t, Term.Number(0)]), Term.Number(0x1F600)),
            Formula.Equal(Term.Apply("tat", [t, Term.Number(1)]), Term.Number(0xD800)),
        ];
        CandidateSearch search = ModelFinder.Find(literals, []);
        Check.True(search.Found is not null, "a case is found: " + search.Reason);
        IReadOnlyList<int>? points = search.Found!.CodePoints("t_1", 1_000);
        Check.True(points is not null, "a length was found");
        Check.Equal("128512 97 97", string.Join(" ", points!), "a lone surrogate half and an unknown place become a");
        Check.Equal("\U0001F600aa", SearchValues.TextOf(points!), "the text is made of whole code points");
        Check.True(SearchValues.TextOf([0xDC00]) is null, "a lone surrogate half is never built");
        Check.Equal("|a|b|z| |0|A|\u00E9|\U0001F600|aa|ab|ba|abc", string.Join("|", SearchValues.Texts([])), "shortest first, letters a to z first");
        Check.True(search.Found.CodePoints("t_9", 1_000) is null, "no length, no text");
    }
}
