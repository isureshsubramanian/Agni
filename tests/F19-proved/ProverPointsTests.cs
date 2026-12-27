using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Replayed;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProverPointsTests
{
    private const string Quantity = "type Quantity = Int where value >= 1 and value <= 1000\n\n";

    [Test]
    private static Task Range_rule_points(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("range rules in proofs", Range_rules_are_used_at_the_right_points),
                ("range rules at runtime", The_rules_the_prover_assumes_are_checked_when_the_program_runs),
            ],
            cancellationToken);

    private static async Task Range_rules_are_used_at_the_right_points(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("an inferred generic result cannot supply the range rule after widening",
                    Quantity + """
                    fn pick<T>(a: T, b: T) -> T { return b }
                    fn plain(q: Quantity) -> Int
                        ensures result >= 1
                    {
                        return pick(q, 0)
                    }
                    """,
                    [new("plain", "ensures result >= 1", string.Empty)], Replay: true),
                new("parameters and base types",
                    Quantity + "type Few = Quantity where value <= 10\n\n"
                    + "fn total(q: Quantity) -> Int\n    ensures result >= 3 and result <= 3000\n{\n    return q * 3\n}\n\n"
                    + "fn few(f: Few) -> Int\n    ensures result <= 10 and result >= 1\n{\n    return f\n}\n\n"
                    + "fn plain(q: Int) -> Int\n    ensures result >= 3\n{\n    return q * 3\n}\n",
                    [
                        new("total", "ensures result >= 3 and result <= 3000"),
                        new("few", "ensures result <= 10 and result >= 1"),
                        new("plain", "ensures result >= 3", string.Empty)
                    ], OverflowFunction: "total", Replay: true),
                new("fields and call results",
                    Quantity + "record Order {\n    qty: Quantity\n    note: Int\n}\n\n"
                    + "fn line(o: Order) -> Int\n    ensures result >= 1\n{\n    return o.qty\n}\n\n"
                    + "fn loose(o: Order) -> Int\n    ensures result >= 1\n{\n    return o.note\n}\n\n"
                    + "fn pick(n: Int) -> Quantity {\n    if n >= 1 and n <= 1000 {\n        return n\n    }\n    return 1\n}\n\n"
                    + "fn uses(n: Int) -> Int\n    ensures result <= 1001\n{\n    return pick(n) + 1\n}\n",
                    [
                        new("line", "ensures result >= 1"),
                        new("loose", "ensures result >= 1", string.Empty),
                        new("uses", "ensures result <= 1001")
                    ], OverflowFunction: "uses"),
                new("untaken choice case",
                    "fn nothing(n: Int) -> Bool {\n    return n > 0 and n < 0\n}\n\ntype Never = Int where nothing(value)\n\n"
                    + "choice Pick {\n    Gone(n: Never)\n    Here(m: Int)\n}\n\n"
                    + "fn which(p: Pick) -> Int\n    ensures result == 1\n{\n    return 2\n}\n\n"
                    + "fn made(m: Int) -> Int\n    ensures result == 1\n{\n    let p = Here(m: m)\n    return 2\n}\n",
                    [
                        new("which", "ensures result == 1", string.Empty),
                        new("made", "ensures result == 1", string.Empty)
                    ]),
                new("function in a range rule",
                    "fn small(n: Int) -> Bool {\n    return n >= 0 and n <= 100\n}\n\ntype Pct = Int where small(value)\n\n"
                    + "fn double(p: Pct) -> Int\n    ensures result <= 200\n{\n    return p + p\n}\n",
                    [
                        new("double", "ensures result <= 200")
                    ], OverflowFunction: "double", Replay: true),
            ],
            cancellationToken);
    }

    private static async Task The_rules_the_prover_assumes_are_checked_when_the_program_runs(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(
            Quantity + "record Order {\n    qty: Quantity\n}\n\n"
            + "fn pick(n: Int) -> Quantity {\n    return n\n}\n\n"
            + "fn order(n: Int) -> Int {\n    let o = Order(qty: n)\n    return o.qty\n}\n\n"
            + "fn takes(q: Quantity) -> Int {\n    return q\n}\n\n"
            + "fn passes(n: Int) -> Int {\n    return takes(n)\n}\n\n"
            + "fn grow(mut q: Quantity, n: Int) {\n    q = n\n}\n\n"
            + "fn grows(n: Int) -> Int {\n    var q: Quantity = 5\n    grow(mut q, n)\n    return q\n}\n",
            "d258rules.agni");
        foreach (string name in (string[])["pick", "order", "passes", "grows"])
        {
            CoreRunResult run = await CoreInterpreter.CallAsync(program, name, [0L], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, run.Outcome, name + "(0) stops at the rule of Quantity");
            Check.Contains("Quantity", run.StopMessage ?? string.Empty);
        }
    }

    [Test]
    private static Task Caller_discovery_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("no caller in the report", A_requires_with_no_caller_shows_no_caller_yet),
                ("no caller in the CLI", Verify_prints_no_caller_yet),
                ("test block caller", A_call_in_a_test_block_is_a_caller),
                ("test block overflow policy", A_test_block_adds_no_overflow_checks_of_its_own),
                ("old values per call", Old_values_are_evaluated_at_each_call),
            ],
            cancellationToken);

    private static async Task A_requires_with_no_caller_shows_no_caller_yet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn lone(x: Int) -> Int\n    requires x > 0\n{\n    return x\n}\n\n"
            + "fn valued(x: Int) -> Int\n    requires x > 0\n{\n    return x\n}\n\n"
            + "fn holder(a: Int) -> Int\n    ensures valued(1) > 0\n{\n    return 1\n}\n",
            cancellationToken);
        PromiseVerdict lone = Promise(report, "lone", "requires x > 0");
        Check.True(lone.NoCaller && !lone.Proved, "lone has no caller yet");
        PromiseVerdict valued = Promise(report, "valued", "requires x > 0");
        Check.True(!valued.NoCaller && !valued.Proved, "a call inside a promise is a caller that is not checked, so not sure");
        Check.Contains("called from a promise", valued.Reason);
    }

    private static async Task Verify_prints_no_caller_yet(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d258-nocaller");
        await kit.WriteAsync("lone.agni", "fn lone(x: Int) -> Int\n    requires x > 0\n{\n    return x\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "lone.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "no caller yet does not fail verify. " + result.Error);
        Check.Contains("no caller yet  lone  requires x > 0", result.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "verify", "lone.agni", "--json").ConfigureAwait(false);
        Check.Contains("\"verdict\": \"no caller yet\"", json.Output.Replace("\":\"", "\": \"", StringComparison.Ordinal));
    }

    private static async Task A_call_in_a_test_block_is_a_caller(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport good = Verify(
            "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\n"
            + "test \"uses g\" {\n    assert g(5) == 5\n    let n = 7\n    assert g(n + 1) == 8\n}\n",
            cancellationToken);
        IsProved(good, "g", "requires x >= 0");
        VerificationReport bad = Verify(
            "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\n"
            + "fn f() -> Int {\n    return g(1)\n}\n\n"
            + "test \"uses g\" {\n    assert g(-1) == -1\n}\n",
            cancellationToken);
        NotSure(bad, "g", "requires x >= 0", "in test \"uses g\"");
        Check.True(!Promise(bad, "g", "requires x >= 0").NoCaller, "a test block is a caller");
    }

    private static async Task A_test_block_adds_no_overflow_checks_of_its_own(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\n"
            + "test \"sums\" {\n    let big = 9_223_372_036_854_775_807\n    assert big + 0 > 0\n    assert g(1) == 1\n}\n",
            cancellationToken);
        Check.Equal(0, report.Overflows.Count, "a test block's own arithmetic is not listed");
        IsProved(report, "g", "requires x >= 0");
    }

    private static async Task Old_values_are_evaluated_at_each_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Bump = "fn bump(mut k: Int)\n    requires k < 1000 and k > -1000\n    ensures k == old(k) + 1\n{\n    k = k + 1\n}\n\n";
        CheckProofCases(
            [
                new("old parameter on repeated calls",
                    Bump
                    + "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n + 2\n{\n    var k = n\n    bump(mut k)\n    bump(mut k)\n    return k\n}\n\n"
                    + "fn wrong(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n + 1\n{\n    var k = n\n    bump(mut k)\n    bump(mut k)\n    return k\n}\n\n"
                    + "fn same(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var k = n\n    bump(mut k)\n    return k\n}\n",
                    [
                        new("twice", "ensures result == n + 2"),
                        new("wrong", "ensures result == n + 1", string.Empty),
                        new("same", "ensures result == n", string.Empty),
                        new("bump", "requires k < 1000 and k > -1000"),
                    ], Replay: true),
                new("old expression using call arguments",
                    "record Acct {\n    bal: Int\n}\n\n"
                    + "fn pay(mut a: Acct, n: Int)\n    requires n >= 0 and n <= 100 and a.bal >= 0 and a.bal <= 1000\n    ensures a.bal == old(a.bal + n)\n{\n    a.bal = a.bal + n\n}\n\n"
                    + "fn spend(b: Int) -> Int\n    requires b >= 0 and b <= 1000\n    ensures result == b + 5\n{\n    var a = Acct(bal: b)\n    pay(mut a, 5)\n    return a.bal\n}\n",
                    [
                        new("spend", "ensures result == b + 5"),
                    ]),
            ],
            cancellationToken);
    }

    [Test]
    private static Task Division_check_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proved nonzero divisor", A_division_by_a_value_proved_not_zero_is_proved),
                ("zero divisor replay", A_division_by_zero_is_broken_with_the_inputs),
                ("compiled check removal", A_proved_division_drops_its_check_only_in_the_compiled_program),
            ],
            cancellationToken);

    private static async Task A_division_by_a_value_proved_not_zero_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn share(a: Int, b: Int) -> Int\n    requires b > 0\n{\n    return a / b\n}\n\n"
            + "fn rest(a: Int, b: Int) -> Int\n    requires b != 0\n{\n    return a % b\n}\n\n"
            + "fn risky(a: Int, b: Int) -> Int\n    requires b != 0\n{\n    return a / b\n}\n\n"
            + "fn open(a: Int, b: Int) -> Int {\n    return a / b\n}\n\n"
            + "fn main() {\n    print(\"{share(7, 2)} {rest(7, 2)} {risky(7, 2)} {open(7, 2)}\")\n}\n",
            cancellationToken);
        AllOverflowsProved(report, "share");
        AllOverflowsProved(report, "rest");
        Check.Contains("smallest whole number by -1", Overflows(report, "risky").Single().Reason);
        Check.Contains("divisor is never 0", Overflows(report, "open").Single().Reason);
        EveryProofPassesTheKernel(report);
    }

    private static async Task A_division_by_zero_is_broken_with_the_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await CounterexampleKit.VerifyAsync(
            "fn open(a: Int, b: Int) -> Int {\n    return a / b\n}\n\n"
            + "fn rest(a: Int, b: Int) -> Int {\n    return a % b\n}\n",
            cancellationToken).ConfigureAwait(false);
        OverflowVerdict open = Overflows(report, "open").Single();
        Check.True(open.IsBroken, "a / b is Broken: " + open.Reason);
        Check.Contains("b = 0", open.Counterexample!.Shown);
        Check.Contains("division by zero", open.Counterexample.Stop);
        Check.Contains("divides by zero", open.Reason);
        OverflowVerdict rest = Overflows(report, "rest").Single();
        Check.True(rest.IsBroken, "a % b is Broken: " + rest.Reason);
    }

    private static async Task A_proved_division_drops_its_check_only_in_the_compiled_program(CancellationToken cancellationToken)
    {
        string source = "fn share(a: Int, b: Int) -> Int\n    requires b > 0\n{\n    return a / b\n}\n\n"
            + "fn open(a: Int, b: Int) -> Int {\n    return a / b\n}\n\n"
            + "fn main() {\n    print(\"{share(-7, 2)} {open(7, 2)}\")\n    print(\"{open(1, 0)}\")\n}\n";
        CoreProgram program = CoreKit.Lower(source, "d258div.agni");
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        Check.Equal(1, report.ProvedSafe.Count(static e => e is CorePrimitive { Operation: CoreOperation.DivideInt }), "only the division in share is proved safe");
        await BehaviourKit.SameAsInterpreterAsync(
            "d258div",
            source,
            "-3 3\n",
            70,
            "Agni stopped the program: division by zero in 1 / 0 at d258div.agni:8:14",
            cancellationToken).ConfigureAwait(false);
    }
}
