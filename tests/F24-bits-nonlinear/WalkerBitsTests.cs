using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Bits;

internal static class WalkerBitsTests
{
    private static ObligationSet Obligations(string source) => ObligationGenerator.Generate(CoreKit.Lower(source, "f24.agni"));

    private static List<Obligation> Of(ObligationSet set, string function, ObligationKind kind) =>
        [.. set.Obligations.Where(o => string.Equals(o.Function, function, StringComparison.Ordinal) && o.Kind == kind)];

    private static string Shown(IEnumerable<Obligation> obligations) =>
        string.Join("\n", obligations.Select(static o => o.Kind + " | " + o.Goal.Text + " | " + o.Limitation));

    [Test]
    private static async Task Code_bit_operators_read_as_proof_terms(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string expression, string term) in (ValueTuple<string, string>[])
        [
            ("x & 0xFF", "(band x_1 255)"),
            ("0xFF & x", "(band x_1 255)"),
            ("y | x", "(bor x_1 y_2)"),
            ("x ^ y", "(bxor x_1 y_2)"),
            ("x ^ 0", "x_1"),
            ("x & -1", "x_1"),
            ("~x", "(- -1 x_1)"),
            ("x & ~0xFF", "(band x_1 -256)"),
            ("x >> 8", "(shr x_1 8)"),
            ("x << 8", "(shl x_1 8)"),
            ("(5 & 3) + (12 ^ 10)", "7"),
            ("1 << 63", "-9223372036854775808"),
            ("-16 >> 2", "-4"),
        ])
        {
            ObligationSet set = Obligations("fn f(x: Int, y: Int) -> Int\n    ensures result == 0\n{\n    return " + expression + "\n}\n");
            Obligation ensures = Of(set, "f", ObligationKind.Ensures).Single();
            Check.Equal("(= " + term + " 0)", ensures.Goal.Text, expression);
            if (term.StartsWith("(b", StringComparison.Ordinal) || term.StartsWith("(sh", StringComparison.Ordinal))
            {
                Check.True(
                    ensures.Assumptions.Any(a => a.Text == "(and (<= -9223372036854775808 " + term + ") (<= " + term + " 9223372036854775807))"),
                    expression + ": a bit result in code keeps the Int range fact");
            }
        }
    }

    [Test]
    private static async Task A_shift_by_a_count_that_is_not_fixed_gets_a_count_obligation(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string body, string[] goals) in (ValueTuple<string, string[]>[])
        [
            ("return x << n", ["(and (<= 0 n_2) (<= n_2 63))"]),
            ("return x >> n", ["(and (<= 0 n_2) (<= n_2 63))"]),
            ("return x << 3", []),
            ("return x >> 63", []),
            ("return x >> 70", ["(and (<= 0 70) (<= 70 63))"]),
            ("return (x & 3) + (x | 3) + (x ^ 3) + ~x", []),
        ])
        {
            ObligationSet set = Obligations("fn f(x: Int, n: Int) -> Int {\n    " + body + "\n}\n");
            Check.SameItems(goals, Of(set, "f", ObligationKind.ShiftCount).Select(static o => o.Goal.Text), body);
        }

        VerificationReport report = Verify(
            "fn bit_set(flags: Int, i: Int) -> Int\n    requires i >= 0 and i < 8\n{\n    return flags | (1 << i)\n}\n\n"
            + "fn any(x: Int, n: Int) -> Int {\n    return x >> n\n}\n",
            cancellationToken);
        OverflowVerdict proved = Overflows(report, "bit_set").Single();
        Check.True(proved.Proved && proved.Operation.Operation == CoreOperation.ShiftLeft, "the count 0 to 7 is proved: " + proved.Reason);
        OverflowVerdict open = Overflows(report, "any").Single();
        Check.True(!open.Proved, "a count with no limits is not proved");
        Check.Contains(Limits.ShiftCount, open.Reason);
        Check.True(!report.ProvedSafe.Contains(proved.Operation), "the emitter keeps the count check until D-354 is built");
    }

    [Test]
    private static async Task A_left_shift_in_a_promise_is_maths_with_a_no_bits_lost_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source =
            "fn f(x: Int, n: Int) -> Int\n    ensures result << 8 == x * 256\n    ensures (x << n) >> n == x\n{\n    return x\n}\n\n"
            + "fn small(x: Int) -> Int\n    requires x >= 0 and x < 1000\n    ensures result << 8 == x * 256\n{\n    return x\n}\n\n"
            + "fn g(y: Int) -> Int\n    ensures result == y\n{\n    return f(y, 3)\n}\n";
        ObligationSet set = Obligations(Source);
        List<Obligation> ensures = Of(set, "f", ObligationKind.Ensures);
        Check.Contains(
            "(and (<= -36028797018963968 x_1) (<= x_1 36028797018963967)) | " + Limits.NoBitsLost,
            Shown(ensures));
        Check.Contains("(= (* 256 x_1) (* 256 x_1))", Shown(ensures));
        Check.Contains("(and (and (<= 0 n_2) (<= n_2 63)) (= (shr (shl x_1 n_2) n_2) x_1)) | " + Limits.NoBitsLost, Shown(ensures));
        Check.Contains("(and (<= 0 n_2) (<= n_2 63)) | " + Limits.PromiseShiftCount, Shown(ensures));
        Check.Equal(0, Of(set, "f", ObligationKind.ShiftCount).Count, "shifts in promises are checked with the promise");
        Obligation call = Of(set, "g", ObligationKind.Ensures).Single();
        string facts = string.Join(" ; ", call.Assumptions.Select(static a => a.Text));
        Check.Contains("(= (* 256 f_result_", facts);
        Check.Contains("(shr (* 8 y_1) 3)", facts);
        Check.True(!set.Obligations.Any(static o => o.Function == "g" && o.Limitation == Limits.NoBitsLost), "a called function's promise adds no check at the call");

        VerificationReport report = Verify(Source, cancellationToken);
        NotSure(report, "f", "ensures result << 8 == x * 256", "'<<' in the promise may lose bits");
        IsProved(report, "small", "ensures result << 8 == x * 256");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Proof_code_reads_a_left_shift_as_maths_with_no_int_limits(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source =
            "lemma halves(x: Int)\n    ensures (x << 1) >> 1 == x\n{\n}\n\n"
            + "lemma unknown(x: Int, n: Int)\n    ensures x << n == x\n{\n}\n\n"
            + "lemma masked(x: Int)\n    ensures x & 255 <= 255\n{\n}\n";
        ObligationSet set = Obligations(Source);
        Obligation halves = Of(set, "halves", ObligationKind.Ensures).Single();
        Check.Equal("(= (shr (* 2 x_1) 1) x_1)", halves.Goal.Text, "lemma reading of (x << 1) >> 1");
        Check.Equal(0, halves.Assumptions.Count, "no Int limits in proof code (D-326)");
        Obligation masked = Of(set, "masked", ObligationKind.Ensures).Single();
        Check.Equal("(<= (band x_1 255) 255)", masked.Goal.Text, "lemma reading of x & 255");
        Check.Equal(0, masked.Assumptions.Count, "a bit result in proof code has no Int limits");
        Check.Equal(0, set.Obligations.Count(static o => o.Kind == ObligationKind.ShiftCount), "proof code is never run, so it has no count checks");

        VerificationReport report = Verify(Source, cancellationToken);
        NotSure(report, "unknown", "ensures x << n == x", Limits.ShiftAmount);
        Check.True(!Promise(report, "halves", "ensures (x << 1) >> 1 == x").IsBroken, "a lemma is never Broken (D-303)");
    }

    [Test]
    private static async Task Promises_proved_before_F24_stay_proved_and_reasons_name_bits(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn keep(x: Int) -> Int\n    requires x < 100\n    ensures result == x + 1\n{\n    let m = (x & 1) | (x >> 2)\n    return x + 1\n}\n\n"
            + "fn same(x: Int) -> Int\n    ensures result == x & 0xFF\n{\n    return 0xFF & x\n}\n\n"
            + "fn low(x: Int) -> Int\n    ensures result >= 0\n{\n    return x & 255\n}\n\n"
            + "fn odd(x: Int) -> Int\n    ensures result >= 0\n{\n    return x & 5\n}\n\n"
            + "fn main() {\n    let a = [1, 2].length\n    print(\"a is {a}\")\n    print(\"{(5 & a) + ~a}\")\n    print(\"{a + 1}\")\n}\n",
            cancellationToken);
        IsProved(report, "keep", "ensures result == x + 1");
        AllOverflowsProved(report, "keep");
        IsProved(report, "same", "ensures result == x & 0xFF");
        NotSure(report, "low", "ensures result >= 0", "bit operations");
        NotSure(report, "odd", "ensures result >= 0", Limits.BitMask);
        IReadOnlyList<OverflowVerdict> main = Overflows(report, "main");
        Check.Equal(2, main.Count, "two additions in main");
        Check.Contains(Limits.Bits, main[0].Reason);
        Check.True(main[1].Proved, "a + 1 with a == 2 fits: " + main[1].Reason);
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Limits_texts_name_what_stops_a_proof(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string text, string part) in (ValueTuple<string, string>[])
        [
            (Limits.BitMask, Limits.Bits),
            (Limits.BitMask, "not a run of ones"),
            (Limits.ShiftAmount, "an amount that is not known"),
            (Limits.ShiftCount, "0 to 63"),
            (Limits.NoBitsLost, "'<<' in the promise may lose bits"),
            (Limits.PromiseShiftCount, "outside 0 to 63"),
            (Limits.SolverBudget, "the algebra solver ran out of steps"),
            (Limits.SolverUnknowns(9, 6), "too many unknowns for the algebra solver: 9 (most 6)"),
            (Limits.NoSumOfSquares, "no sum-of-squares proof found; a lemma may help"),
        ])
        {
            Check.Contains(part, text);
        }

        Check.True(Limits.IsValueLimit(Limits.BitMask) && Limits.IsValueLimit(Limits.ShiftAmount), "bit limits belong to values, not to the whole path");
    }
}
