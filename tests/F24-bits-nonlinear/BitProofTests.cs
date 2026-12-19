using Agni.Obligations;
using Agni.Prover;
using Agni.TestRunner;
using Agni.Tests.Replayed;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Bits;

internal static class BitProofTests
{
    private const string LowByte = "fn low_byte(x: Int) -> Int\n    ensures result >= 0 and result <= 255\n{\n    return x & 0xFF\n}\n";

    private const string LowByteIsRem = "fn low_byte_is_rem(x: Int) -> Int\n    requires x >= 0\n    ensures result == x % 256\n{\n    return x & 0xFF\n}\n";

    private const string Split = "fn split(x: Int) -> Int\n    ensures (result << 8) + (x & 0xFF) == x\n{\n    return x >> 8\n}\n";

    private const string Pack = "fn pack(hi: Int, lo: Int) -> Int\n    requires hi >= 0 and hi <= 255 and lo >= 0 and lo <= 255\n    ensures result >= 0 and result <= 65535 and result >> 8 == hi and result & 0xFF == lo\n{\n    return (hi << 8) | lo\n}\n";

    private const string ClearLow = "fn clear_low(x: Int) -> Int\n    ensures result <= x and x - result <= 255\n{\n    return x & ~0xFF\n}\n";

    private const string AndSmaller = "fn and_smaller(a: Int, b: Int) -> Int\n    requires a >= 0\n    ensures result >= 0 and result <= a\n{\n    return a & b\n}\n";

    private const string OrXor = "fn or_xor(a: Int, b: Int) -> Int\n    requires a >= 0 and a < 1024 and b >= 0 and b < 1024\n    ensures result >= 0 and result < 1024 and result <= a + b\n{\n    return a | b\n}\n";

    private const string Nibble = "fn nibble(b: Byte) -> Int\n    ensures result >= 0 and result <= 15\n{\n    return (b.to_int() & 0xF0) >> 4\n}\n";

    private const string BitSet = "fn bit_set(flags: Int, i: Int) -> Int\n    requires i >= 0 and i < 8 and flags >= 0 and flags < 256\n    ensures result >= 0 and result < 256\n{\n    return flags | (1 << i)\n}\n";

    [Test]
    private static async Task The_bit_samples_B1_to_B9_are_proved_with_certificates_the_kernel_accepts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string function, string source, string promise, string rule) in (ValueTuple<string, string, string, string>[])
        [
            ("low_byte", LowByte, "ensures result >= 0 and result <= 255", " mask "),
            ("low_byte_is_rem", LowByteIsRem, "ensures result == x % 256", " mask "),
            ("split", Split, "ensures (result << 8) + (x & 0xFF) == x", " mask "),
            ("pack", Pack, "ensures result >= 0 and result <= 65535 and result >> 8 == hi and result & 0xFF == lo", " shift "),
            ("clear_low", ClearLow, "ensures result <= x and x - result <= 255", " mask "),
            ("and_smaller", AndSmaller, "ensures result >= 0 and result <= a", " bits "),
            ("or_xor", OrXor, "ensures result >= 0 and result < 1024 and result <= a + b", " bits "),
            ("nibble", Nibble, "ensures result >= 0 and result <= 15", " field "),
            ("bit_set", BitSet, "ensures result >= 0 and result < 256", " eval "),
        ])
        {
            VerificationReport report = Verify(source, cancellationToken);
            IsProved(report, function, promise);
            Check.True(
                report.Results.Any(r => r.Proved && r.Obligation.Function == function && r.Certificate!.Contains(rule, StringComparison.Ordinal)),
                function + " is proved with the kernel rule" + rule);
            Check.True(report.Overflows.Where(o => o.Function == function).All(static o => o.Proved), function + ": every overflow and shift count is proved");
            EveryProofPassesTheKernel(report);
        }
    }

    [Test]
    private static async Task A_shift_by_a_count_with_few_values_is_split_into_one_case_per_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            BitSet
            + "\nfn down(x: Int, n: Int) -> Int\n    requires x >= 0 and n >= 1 and n <= 3\n    ensures result <= x / 2\n{\n    return x >> n\n}\n"
            + "\nfn up(x: Int, n: Int) -> Int\n    requires x >= 0 and x < 16 and n >= 0 and n <= 59\n    ensures result >= x\n{\n    return x << n\n}\n"
            + "\nfn wide(x: Int, n: Int) -> Int\n    requires x >= 0 and x < 16\n    ensures result >= x\n{\n    return x << n\n}\n",
            cancellationToken);
        IsProved(report, "down", "ensures result <= x / 2");
        IsProved(report, "up", "ensures result >= x");
        NotSure(report, "wide", "ensures result >= x", Limits.ShiftAmount);
        string certificate = report.Results.First(r => r.Proved && r.Obligation.Function == "bit_set" && r.Obligation.Kind == ObligationKind.Ensures).Certificate!;
        Check.Contains("(or (= i_2 0) (or (= i_2 1)", certificate);
        Check.Contains("eval (shl 1 7) : (= (shl 1 7) 128)", certificate);
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task The_cases_rule_is_the_last_resort_and_can_be_switched_off(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Twice = "fn twice(x: Int) -> Int\n    requires x >= 0 and x <= 255\n    ensures result == x\n{\n    return (x ^ 0x5A) ^ 0x5A\n}\n";
        VerificationReport on = Verify(Twice + "\n" + Pack, cancellationToken);
        IsProved(on, "twice", "ensures result == x");
        Check.True(on.Results.Any(static r => r.Proved && r.Obligation.Function == "twice" && r.Certificate!.Contains(" cases #", StringComparison.Ordinal)), "twice needs cases");
        Check.True(!on.Results.Any(static r => r.Obligation.Function == "pack" && r.Certificate is { } c && c.Contains(" cases #", StringComparison.Ordinal)), "pack is proved by bit facts before cases is tried");
        EveryProofPassesTheKernel(on);
        using (BitSearch.WithoutCases())
        {
            VerificationReport off = Verify(Twice + "\n" + Pack, cancellationToken);
            Check.True(!Promise(off, "twice", "ensures result == x").Proved, "without cases, twice is not sure");
            IsProved(off, "pack", "ensures result >= 0 and result <= 65535 and result >> 8 == hi and result & 0xFF == lo");
            Check.True(off.Results.Any(static r => r.Proved && r.Obligation.Function == "pack" && r.Certificate!.Contains(" bits (shl hi_1 8) lo_2 8 ", StringComparison.Ordinal)), "pack by bits 8");
            EveryProofPassesTheKernel(off);
        }

        Term x = Term.Name("x");
        Term y = Term.Name("y");
        Formula xByte = Formula.And(Formula.AtMost(Term.Number(0), x), Formula.AtMost(x, Term.Number(255)));
        foreach ((Formula goal, Formula[] facts, bool proved) in (ValueTuple<Formula, Formula[], bool>[])
        [
            (Formula.Equal(Bit("bxor", Bit("bxor", x, Term.Number(90)), Term.Number(90)), x), [xByte], true),
            (Formula.Equal(Bit("bxor", Bit("bxor", x, Term.Number(90)), Term.Number(91)), x), [xByte], false),
            (Formula.Equal(Bit("bxor", Bit("bxor", x, Term.Number(90)), Term.Number(90)), x), [Formula.AtMost(Term.Number(0), x), Formula.AtMost(x, Term.Number(65536))], false),
            (Formula.Below(Bit("band", Bit("bxor", x, y), Term.Number(3)), Term.Number(3)), [xByte, Formula.Equal(y, Term.Exact(TermKind.Add, x, Term.Number(1)))], false),
            (Formula.Not(Formula.Equal(Term.Exact(TermKind.Remainder, Term.Exact(TermKind.Multiply, x, x), Term.Number(7)), Term.Number(3))), [xByte], true),
            (Formula.Not(Formula.Equal(Term.Exact(TermKind.Remainder, Term.Exact(TermKind.Multiply, x, x), Term.Number(7)), Term.Number(2))), [xByte], false),
            (Formula.AtMost(Term.Number(0), Term.Exact(TermKind.Subtract, Term.Exact(TermKind.Multiply, Term.Exact(TermKind.Multiply, x, x), x), x)), [Formula.AtMost(Term.Number(0), x), Formula.AtMost(x, Term.Number(1000))], true),
            (Formula.Not(Formula.Equal(Term.Exact(TermKind.Remainder, Term.Exact(TermKind.Multiply, x, x), Term.Number(7)), Term.Number(3))), [Formula.AtMost(Term.Number(0), x), Formula.AtMost(x, Term.Number(65536))], false),
        ])
        {
            ProofAttempt attempt = AutoProver.Prove(goal, facts);
            Check.Equal(proved, attempt.Found, goal.Text + ": " + attempt.Reason);
            Check.True(!attempt.Found || !goal.Text.Contains("(% (* x x) 7)", StringComparison.Ordinal) || attempt.Certificate!.Contains(" cases #", StringComparison.Ordinal), goal.Text + ": a small range with no bit operation is proved by cases (D-397)");
            if (attempt.Found)
            {
                Check.True(global::Agni.Kernel.ProofKernel.Check(goal.Text, [.. facts.Select(static f => f.Text)], attempt.Certificate!).IsAccepted, goal.Text + ": the kernel accepts the certificate");
            }
        }
    }

    [Test]
    private static async Task Bit_promises_that_are_false_or_lose_bits_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await CounterexampleKit.VerifyAsync(
            "fn r1(x: Int) -> Int\n    requires x >= 0\n    ensures result >= x\n{\n    return x << 1\n}\n\n"
            + "fn r2(x: Int) -> Int\n    ensures (result >> 1) == x\n{\n    return x << 1\n}\n\n"
            + "fn r3(a: Int, b: Int) -> Int\n    ensures result <= a\n{\n    return a & b\n}\n\n"
            + "fn r4(a: Int, b: Int) -> Int\n    ensures result <= a + b\n{\n    return a | b\n}\n\n"
            + "fn r8(x: Int, n: Int) -> Int\n    requires n >= -1 and n <= 3\n{\n    return x << n\n}\n\n"
            + "lemma r10(x: Int)\n    ensures (x << 1) >> 1 == x\n{\n}\n\n"
            + "fn r10code(x: Int) -> Int\n    ensures (result >> 1) == x\n{\n    return x << 1\n}\n\n"
            + "fn r12(x: Int) -> Int\n    ensures result == x % 256\n{\n    return x & 0xFF\n}\n\n"
            + "fn r13a(x: Int) -> Int\n    ensures result >= 0 and result <= 255\n{\n    return 0xFF & x\n}\n\n"
            + "fn r13b(x: Int) -> Int\n    ensures result >= 0 and result <= 255\n{\n    return x & 0xFF\n}\n\n"
            + "fn r8one(n: Int) -> Int\n    requires n >= -1 and n <= 3\n{\n    return 1 << n\n}\n\n"
            + "fn r14(x: Int, y: Int) -> Int\n    requires x >= 0 and x <= 255 and y >= 0 and y <= 255\n    ensures result != 3\n{\n    return (x * x + y * y * y) % 11\n}\n\n"
            + "fn r15(x: Int) -> Int\n    requires x >= -300 and x <= 300\n    ensures result != 4\n{\n    return x * x % 7\n}\n\n"
            + "fn r16(x: Int, y: Int) -> Int\n    requires x >= 0 and x <= 255 and y >= 0 and y <= 255\n    ensures (result ^ 0x0F) != 0x0C\n{\n    return (x * y) & 0xFF\n}\n",
            cancellationToken).ConfigureAwait(false);
        foreach ((string function, string promise, string inputs) in (ValueTuple<string, string, string>[])
        [
            ("r1", "ensures result >= x", "x = 4611686018427387904"),
            ("r2", "ensures (result >> 1) == x", "x = 4611686018427387904"),
            ("r3", "ensures result <= a", "a = -1, b = 0"),
            ("r4", "ensures result <= a + b", "a = -1, b = -1"),
            ("r10code", "ensures (result >> 1) == x", "x = 4611686018427387904"),
            ("r12", "ensures result == x % 256", "x = -1"),
            ("r14", "ensures result != 3", "x = 5, y = 0"),
            ("r15", "ensures result != 4", "x = 2"),
            ("r16", "ensures (result ^ 0x0F) != 0x0C", "x = 3, y = 1"),
        ])
        {
            CounterexampleKit.IsBroken(report, function, promise, inputs);
        }

        IsProved(report, "r10", "ensures (x << 1) >> 1 == x");
        foreach ((string function, string inputs) in (ValueTuple<string, string>[]) [("r8", "x = 0, n = -1"), ("r8one", "n = -1")])
        {
            OverflowVerdict count = Overflows(report, function).Single();
            Check.True(count.IsBroken, "R8: a count that may be -1 is Broken: " + count.Reason);
            Check.Equal(inputs, count.Counterexample!.Shown, "the inputs of " + function);
            Check.Contains("shift count out of range", count.Counterexample.Stop);
        }

        IsProved(report, "r13a", "ensures result >= 0 and result <= 255");
        IsProved(report, "r13b", "ensures result >= 0 and result <= 255");
        EveryProofPassesTheKernel(report);
    }

    private static Term Bit(string head, Term a, Term b) => Term.Apply(head, [a, b]);
}
