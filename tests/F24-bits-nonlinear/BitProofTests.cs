using Agni.Obligations;
using Agni.Prover;
using Agni.TestRunner;
using Agni.Tests.Replayed;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Bits;

internal static class BitProofTests
{
    private const string Pack = "fn pack(hi: Int, lo: Int) -> Int\n    requires hi >= 0 and hi <= 255 and lo >= 0 and lo <= 255\n    ensures result >= 0 and result <= 65535 and result >> 8 == hi and result & 0xFF == lo\n{\n    return (hi << 8) | lo\n}\n";

    private const string BitSet = "fn bit_set(flags: Int, i: Int) -> Int\n    requires i >= 0 and i < 8 and flags >= 0 and flags < 256\n    ensures result >= 0 and result < 256\n{\n    return flags | (1 << i)\n}\n";

    [Test]
    private static async Task The_bit_samples_B1_to_B9_are_proved_with_certificates_the_kernel_accepts(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await BitsKit.SampleAsync("bits", cancellationToken).ConfigureAwait(false), cancellationToken);
        foreach ((string function, string promise, string rule) in (ValueTuple<string, string, string>[])
        [
            ("low_byte", "ensures result >= 0 and result <= 255", " mask "),
            ("low_byte_is_rem", "ensures result == x % 256", " mask "),
            ("split", "ensures (result << 8) + (x & 0xFF) == x", " mask "),
            ("pack", "ensures result >= 0 and result <= 65535 and result >> 8 == hi and result & 0xFF == lo", " shift "),
            ("clear_low", "ensures result <= x and x - result <= 255", " mask "),
            ("and_smaller", "ensures result >= 0 and result <= a", " bits "),
            ("or_xor", "ensures result >= 0 and result < 1024 and result <= a + b", " bits "),
            ("nibble", "ensures result >= 0 and result <= 15", " field "),
            ("bit_set", "ensures result >= 0 and result < 256", " eval "),
        ])
        {
            IsProved(report, function, promise);
            Check.True(
                report.Results.Any(r => r.Proved && r.Obligation.Function == function && r.Certificate!.Contains(rule, StringComparison.Ordinal)),
                function + " is proved with the kernel rule" + rule);
            Check.True(report.Overflows.Where(o => o.Function == function).All(static o => o.Proved), function + ": every overflow and shift count is proved");
        }

        EveryProofPassesTheKernel(report);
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
            await BitsKit.SampleAsync("bits-broken", cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        foreach ((string function, string promise, string inputs) in (ValueTuple<string, string, string>[])
        [
            ("r1", "ensures result >= x", "x = 4611686018427387904"),
            ("r2", "ensures (result >> 1) == x", "x = 4611686018427387904"),
            ("r3", "ensures result <= a", "a = -1, b = 0"),
            ("r4", "ensures result <= a + b", "a = -1, b = -1"),
            ("r10code", "ensures (result >> 1) == x", "x = 4611686018427387904"),
            ("r12", "ensures result == x % 256", "x = -1"),
            ("tried_cubes", "ensures result != 3", "x = 5, y = 0"),
            ("tried_squares", "ensures result != 4", "x = 2"),
            ("tried_mask", "ensures (result ^ 0x0F) != 0x0C", "x = 3, y = 1"),
            ("own_shift", "ensures (result << 62) != 7", "x = -3"),
        ])
        {
            CounterexampleKit.IsBroken(report, function, promise, inputs);
        }

        foreach ((string function, string reason) in (ValueTuple<string, string>[]) [("lost_kept", "is not kept when run with n = 1"), ("lost_start", "fails at the start when run with n = 1")])
        {
            LoopVerdict loop = report.Loops.Single(l => string.Equals(l.Function, function, StringComparison.Ordinal) && l.Promise.IsInvariant);
            Check.True(loop.IsBroken, function + ": a run that stops at the invariant's own '<<' shows it Broken: " + loop.Reason);
            Check.Equal(reason, loop.Reason, function + " reason");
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
