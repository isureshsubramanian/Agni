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
            ("let k = 60 + 10\n    return x >> k", ["(and (<= 0 70) (<= 70 63))"]),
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
        Check.True(report.ProvedSafe.Contains(proved.Operation), "a proved count reaches the emitter, which drops its check (D-354)");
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
    private static async Task Left_shifts_in_invariants_type_rules_and_large_proof_shifts_read_as_maths(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string source, string function, string promise, string[] parts, bool proved) in (ValueTuple<string, string, string, string[], bool>[])
        [
            (
                "fn f(n: Int) -> Int\n    requires n >= 0 and n <= 10\n{\n    var i = 0\n    while i < n\n        invariant i << 2 <= n * 4\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n",
                "f", "invariant i << 2 <= n * 4", ["(<= (* 4 ", "(<= -2305843009213693952 ", "| " + Limits.InvariantNoBitsLost], true
            ),
            (
                "fn f(x: Int) -> Int {\n    var i = 0\n    while i < 3\n        invariant x << 1 == x + x\n        decreases 3 - i\n    {\n        i += 1\n    }\n    return i\n}\n",
                "f", "invariant x << 1 == x + x", ["(= (* 2 x_", "| " + Limits.InvariantNoBitsLost], false
            ),
            (
                "type Small = Int where value >= 0 and value <= 1000 and value << 2 < 4000\n\nfn g(s: Small) -> Int\n    ensures result * 4 < 4000\n{\n    return s\n}\n",
                "g", "ensures result * 4 < 4000", ["(< (* 4 s_1) 4000)"], true
            ),
            (
                "lemma big(x: Int)\n    ensures x << 70 == (x << 35) << 35\n{\n}\n",
                "big", "ensures x << 70 == (x << 35) << 35", ["(= (* 1180591620717411303424 x_1) (* 34359738368 (* 34359738368 x_1)))"], true
            ),
            (
                "lemma huge(x: Int)\n    ensures x << 4000 == x << 4000\n{\n}\n",
                "huge", "ensures x << 4000 == x << 4000", [], false
            ),
        ])
        {
            ObligationSet set = Obligations(source);
            string shown = Shown(set.Obligations.Where(o => o.Function == function))
                + "\n" + string.Join("\n", set.Obligations.Where(o => o.Function == function).SelectMany(static o => o.Assumptions).Select(static a => a.Text));
            foreach (string part in parts)
            {
                Check.Contains(part, shown);
            }

            VerificationReport report = Verify(source, cancellationToken);
            bool isProved = promise.StartsWith("invariant", StringComparison.Ordinal)
                ? report.Loops.Single(l => l.Function == function && l.Promise.Text == promise).Proved
                : Promise(report, function, promise).Proved;
            Check.Equal(proved, isProved, function + ": " + promise);
        }

        Agni.Diagnostics.Diagnostic[] errors = [.. CoreKit.Checked("type Wide = Int where value << 2 < 100\n", "f24.agni").AllDiagnostics];
        Check.Equal(Agni.Diagnostics.DiagnosticCodes.RangeRuleMayStop.Code, errors.Single().Code, "an unguarded '<<' in a type rule may lose bits and stop the program");
        Check.Contains("lose bits in a '<<' and stop the program", errors.Single().Message);
        Check.Contains("value >= -2305843009213693952 and value <= 2305843009213693951", errors.Single().Message);
        foreach ((string source, string[] codes) in (ValueTuple<string, string[]>[])
        [
            ("fn f(x: Int) -> Int {\n    return x << -1\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("test \"t\" {\n    let x = 5 >> (64)\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return x >> (60 + 10)\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return x << 2 * 40\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return x << (0 - 1)\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return x >> -(1)\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return x >> (1 << 7)\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int {\n    return (x << (60 + 3)) + (x >> (64 - 1))\n}\n", []),
            ("fn f(x: Int) -> Int {\n    return x >> (9223372036854775807 + 1)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    return x >> (5 / 0)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code]),
            ("fn f(x: Int) -> Int {\n    return x + (9223372036854775807 + 1) * 2\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    return x * -(-9223372036854775808)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    return x + -9223372036854775808 / -1\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    return x + (-9223372036854775807 - 1) + (1 << 63) + 7 % -1\n}\n", []),
            ("test \"t\" {\n    assert 10 % (3 - 3) == 1\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code]),
            ("fn main() {\n    if 4611686018427387904 * 2 > 0 {\n        print(\"{0 - 9223372036854775807 - 2}\")\n    }\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code, Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn g(n: Int) -> Int {\n    return n\n}\n\nfn f(x: Int) -> Int {\n    return g(3037000500 * 3037000500)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    let y = 1.0 / 0.0\n    return x\n}\n", []),
            ("lemma f(n: Int)\n    ensures n + (9223372036854775807 + 1) > n\n{\n}\n", []),
            ("fn f(x: Int) -> Int\n    ensures result < 9223372036854775807 + 1\n{\n    return x\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int {\n    let big = 9223372036854775807\n    let zero = 0\n    return big + 1 + x / zero\n}\n", []),
            ("fn f(x: Int) -> Int {\n    return x / 0 + x % (5 - 5) + x / (5 - 4)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code, Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code]),
            ("fn f(x: Int) -> Int\n    requires x % 0 == 1\n    ensures result > -(-9223372036854775808)\n{\n    return x\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code, Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(n: Int) -> Int {\n    var i = 0\n    while i < n\n        invariant i <= 4611686018427387904 * 2\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("type Small = Int where value < 9223372036854775807 + 1\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("type Wide = Int where value + (9223372036854775807 + 1) > 0\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("type Zero = Int where value / (5 - 5) > 0\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code]),
            ("type Half = Int where value >= 0 and value <= 10 and value / (7 - 5) < 6\n", []),
            ("fn f(x: Int) -> Int\n    ensures result >> 70 == 0\n{\n    return x\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(x: Int) -> Int\n    requires x << (60 + 10) == 0\n    ensures result >> (64 - 1) == 0\n{\n    return 0\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("fn f(n: Int) -> Int {\n    var i = 0\n    while i < n\n        invariant i >> 64 <= n\n        decreases (n - i) << -1\n    {\n        i += 1\n    }\n    return i\n}\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code, Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("lemma big(x: Int)\n    requires x >> 64 == 0\n    ensures x << 70 == (x << 35) << 35\n{\n    calc { x << 70 == (x << 35) << 35 }\n}\n", []),
            ("type S = Int where value >> 70 == 0\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("type S = Int where value << -1 == 0 and value >> 64 == 0\n", [Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code, Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("type S = Int where value << (60 + 10) == 0 and value + 1 > 0\n", [Agni.Diagnostics.DiagnosticCodes.RangeRuleMayStop.Code, Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code]),
            ("type S = Int where value >= 0 and value <= 10 and value >> (64 - 1) == 0\n", []),
            ("type Small = Int where value >= 0 and value <= 10\n\ntype Tiny = Small where value <= 5\n\nfn f(x: Small, y: Tiny) -> Int {\n    return x / 0 + y % (2 - 2)\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code, Agni.Diagnostics.DiagnosticCodes.WrittenDivisionByZero.Code]),
            ("fn f(b: Byte) -> Int {\n    return b / 0\n}\n", [Agni.Diagnostics.DiagnosticCodes.OperatorNotForType.Code]),
            ("fn f(x: Int) -> Int {\n    let k = 70\n    return x >> k\n}\n", []),
            ("type Review24Top = Int where value < (1 << 63)\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn review24(x: Int) -> Int\n    ensures result < (1 << 63)\n{\n    return x\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn review24(n: Int) -> Int {\n    var i = 0\n    while i < n\n        invariant i < (3 << 62)\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n", [Agni.Diagnostics.DiagnosticCodes.WrittenNumbersOverflow.Code]),
            ("fn f(x: Int) -> Int\n    ensures result < (1 << 62) and result > -(1 << 62) - (1 << 62)\n{\n    return 0\n}\n", []),
            ("type S = Int where value >= 0 and value <= 63 and (1 << value) > 0\n", [Agni.Diagnostics.DiagnosticCodes.RangeRuleMayStop.Code]),
        ])
        {
            Check.SameItems(codes, CoreKit.Checked(source, "f24.agni").AllDiagnostics.Where(static d => d.Severity == Agni.Diagnostics.Severity.Error).Select(static d => d.Code), source);
        }

        Agni.Diagnostics.Diagnostic[] mixed = [.. CoreKit.Checked("type S = Int where value << (60 + 10) == 0 and value + 1 > 0\n", "f24.agni").AllDiagnostics];
        Check.Contains("value >= 0 and value <= 1", mixed.Single(static d => d.Code == Agni.Diagnostics.DiagnosticCodes.RangeRuleMayStop.Code).Message);
        Check.DoesNotContain("63", mixed.Single(static d => d.Code == Agni.Diagnostics.DiagnosticCodes.RangeRuleMayStop.Code).Message);
        Check.Contains("shifts by 70 places", mixed.Single(static d => d.Code == Agni.Diagnostics.DiagnosticCodes.ShiftCountOutOfRange.Code).Message);
        Check.Contains(
            "'x % (5 - 5)' divides by '5 - 5', which works out to 0",
            CoreKit.Checked("fn f(x: Int) -> Int {\n    return x % (5 - 5)\n}\n", "f24.agni").AllDiagnostics.Single().Message);
    }

    [Test]
    private static async Task Promises_proved_before_F24_stay_proved_and_simple_bit_promises_now_prove(CancellationToken cancellationToken)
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
        IsProved(report, "low", "ensures result >= 0");
        IsProved(report, "odd", "ensures result >= 0");
        IReadOnlyList<OverflowVerdict> main = Overflows(report, "main");
        Check.Equal(2, main.Count, "two additions in main");
        Check.True(main.All(static o => o.Proved), "(5 & a) + ~a and a + 1 with a == 2 fit: " + string.Join("; ", main.Select(static o => o.Reason)));
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Limits_texts_name_what_stops_a_proof(CancellationToken cancellationToken)
    {
        string proofs = await File.ReadAllTextAsync(BitsKit.KitPath("PROOFS.md"), cancellationToken).ConfigureAwait(false)
            + "\n" + await File.ReadAllTextAsync(BitsKit.KitPath("PROOF-MESSAGES.md"), cancellationToken).ConfigureAwait(false);
        foreach ((string text, string part) in (ValueTuple<string, string>[])
        [
            (Limits.Bits, "limits on the inputs (from range types or requires) often help"),
            (Limits.BitMask, Limits.Bits),
            (Limits.BitMask, "not a run of ones"),
            (Limits.ShiftAmount, "the shift amount can take more than one value"),
            (Limits.ShiftCount, "0 to 63"),
            (Limits.NoBitsLost, "'<<' in the promise may lose bits"),
            (Limits.InvariantNoBitsLost, "'<<' in the invariant may lose bits"),
            (Limits.PromiseShiftCount, "outside 0 to 63"),
            (Limits.SolverBudget, "the algebra solver ran out of steps"),
            (Limits.SolverUnknowns(9, 6), "too many unknowns for the algebra solver: 9 (most 6)"),
            (Limits.NoSumOfSquares, "no sum-of-squares proof found; a lemma may help"),
            (Limits.NonLinear, "other facts about products need non-linear arithmetic"),
            (Limits.TwoProducts, "comparing two products needs non-linear arithmetic"),
        ])
        {
            Check.Contains(part, text);
            Check.True(!text.Contains("cannot prove yet", StringComparison.Ordinal), "a bit or solver text no longer says Agni cannot prove it yet: " + text);
        }

        foreach ((string code, string text) in Limits.SolverCoded)
        {
            Check.Contains("`" + code + "`", proofs);
            Check.Contains(text.TrimEnd(' ', ':'), proofs);
        }

        foreach (string text in (string[])[Limits.Bits, "here a bit mask is not a run of ones", "here the shift amount can take more than one value, and shifts are worked out only for a fixed amount", Limits.NoBitsLost])
        {
            Check.Contains(text, proofs);
        }

        Check.True(Limits.IsValueLimit(Limits.BitMask) && Limits.IsValueLimit(Limits.ShiftAmount), "bit limits belong to values, not to the whole path");
    }
}
