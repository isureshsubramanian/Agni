using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class MainRunTests
{
    private const string Root = "fn root_floor(n: Int) -> Int\n    requires n >= 0\n{\n    return n / 2\n}\n\n";

    private const string Requires = "requires n >= 0";

    private const string Square = "fn main() {\n    let big = 4_000_000_000\n    print(\"{big * big}\")\n}\n";

    [Test]
    private static Task Check_does_not_run_main(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check and contracts", Check_and_contracts_do_not_run_main_to_confirm_a_broken_call),
                ("CLI check and verify", Check_on_the_command_line_does_not_run_main_and_verify_reports_broken),
                ("overflow during check", An_overflow_in_main_is_not_run_by_check),
            ],
            cancellationToken);

    private static async Task Check_and_contracts_do_not_run_main_to_confirm_a_broken_call(CancellationToken cancellationToken)
    {
        VerificationReport report = await CheckAsync(Root + "fn main() {\n    print(\"{root_floor(-1)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "root_floor", Requires);
        Check.True(!verdict.IsBroken && !verdict.Proved, "not sure without running main: " + verdict.Reason);
        Check.True(!verdict.Reason.Contains("main() was", StringComparison.Ordinal), "main was not run: " + verdict.Reason);
    }

    private static async Task Check_on_the_command_line_does_not_run_main_and_verify_reports_broken(CancellationToken cancellationToken)
    {
        string source = Root + "fn main() {\n    print(\"hello from main\")\n    print(\"{root_floor(-1)}\")\n}\n";
        using CliKit kit = CliKit.Open("d288-check");
        await kit.WriteAsync("root.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult check = await kit.AgniAsync(cancellationToken, "check", "root.agni").ConfigureAwait(false);
        Check.Equal(0, check.ExitCode, "check passes. " + check.Error);
        Check.Contains("Promises: 0 of 1 promise proved; 1 of 1 arithmetic check proved.", check.Output);
        Check.True(!check.Output.Contains("hello from main", StringComparison.Ordinal) && !check.Error.Contains("hello from main", StringComparison.Ordinal), "main printed nothing");
        ProcessResult contracts = await kit.AgniAsync(cancellationToken, "contracts", "root.agni").ConfigureAwait(false);
        Check.True(!contracts.Output.Contains("Broken:", StringComparison.Ordinal), "contracts did not report a run of main: " + contracts.Output);
        ProcessResult verify = await kit.AgniAsync(cancellationToken, "verify", "root.agni").ConfigureAwait(false);
        Check.Equal(1, verify.ExitCode, "Broken fails verify. " + verify.Error);
        Check.Contains("fails when main() is run", verify.Output);
        Check.True(!verify.Output.Contains("hello from main", StringComparison.Ordinal), "the replay prints nothing");
    }

    [Test]
    private static Task Main_arithmetic_replay_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("overflow", An_overflow_in_main_is_broken_when_running_main_stops_there),
                ("division by zero", A_division_by_zero_in_main_is_broken_when_running_main_stops_there),
                ("earlier runtime stop", An_overflow_after_main_stops_for_another_reason_stays_not_sure),
                ("unreached overflow", An_overflow_main_never_reaches_stays_not_sure_and_says_main_was_run),
                ("range conversion in main", A_broken_range_conversion_in_main_is_reported_broken),
                ("map postcondition via main", A_false_postcondition_on_a_map_function_is_broken_when_main_stops_there),
                ("multi-file map postcondition via main", static async cancellationToken =>
                {
                    using CliKit kit = CliKit.Open("f20-multifile-main-replay");
                    string app =
                        "use helpers\n\n"
                        + "type Qty = Int where value >= 1 and value <= 3\n\n"
                        + "fn score(reading: Map<Text, Qty>) -> Int\n    ensures result >= 0\n{\n    return -1\n}\n\n"
                        + "fn main() {\n    print(\"{helpers.one()}\")\n    let m: Map<Text, Qty> = [\"a\": 1]\n    print(\"{score(m)}\")\n}\n";
                    string helpers = new string('/', 2) + " Gives the default quantity.\n"
                        + "pub fn one() -> Int {\n    return 1\n}\n";
                    await kit.WriteAsync("app.agni", app, cancellationToken).ConfigureAwait(false);
                    await kit.WriteAsync("helpers.agni", helpers, cancellationToken).ConfigureAwait(false);
                    ProcessResult verify = await kit.AgniAsync(cancellationToken, "verify", "app.agni").ConfigureAwait(false);
                    Check.Equal(1, verify.ExitCode, "multi-file main replay breaks false map postcondition: " + verify.Output + verify.Error);
                    Check.Contains("Broken    app.score  ensures result >= 0", verify.Output);
                    Check.Contains("it fails when run with reading = [:]", verify.Output);
                }),
            ],
            cancellationToken);

    private static async Task An_overflow_in_main_is_broken_when_running_main_stops_there(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Square, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<OverflowVerdict> overflows = ProvedKit.Overflows(report, "main");
        Check.Equal(1, overflows.Count, "one arithmetic check in main");
        OverflowVerdict verdict = overflows[0];
        Check.True(verdict.IsBroken, "the overflow is Broken: " + verdict.Reason);
        Check.True(verdict.Counterexample!.FixedCall, "found by running main");
        Check.Equal("it overflows when main() is run", verdict.Reason, "the reason");
        Check.Equal("Agni stopped the program: whole-number overflow in 4000000000 * 4000000000 at f20.agni:3:17", verdict.Counterexample.Stop, "the stop");
    }

    private static async Task A_division_by_zero_in_main_is_broken_when_running_main_stops_there(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync("fn main() {\n    let d = 3 - 3\n    print(\"{10 / d}\")\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowVerdict? verdict = ProvedKit.Overflows(report, "main").FirstOrDefault(static o => !o.Proved);
        Check.True(verdict is { IsBroken: true }, "the division is Broken: " + verdict?.Reason);
        Check.Equal("it divides by zero when main() is run", verdict!.Reason, "the reason");
        Check.Contains("division by zero", verdict.Counterexample!.Stop);
    }

    private static async Task An_overflow_in_main_is_not_run_by_check(CancellationToken cancellationToken)
    {
        VerificationReport report = await CheckAsync(Square, cancellationToken).ConfigureAwait(false);
        OverflowVerdict verdict = ProvedKit.Overflows(report, "main")[0];
        Check.True(!verdict.IsBroken && !verdict.Proved, "not sure");
        Check.True(!verdict.Reason.Contains("main() was", StringComparison.Ordinal), "main was not run: " + verdict.Reason);
    }

    private static async Task An_overflow_after_main_stops_for_another_reason_stays_not_sure(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\nfn main() {\n    let b = 5_000_000_000\n    print(\"{boom(3_000_000)}\")\n    print(\"{b * b}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        OverflowVerdict verdict = ProvedKit.Overflows(report, "main")[0];
        Check.True(!verdict.IsBroken && !verdict.Proved, "the overflow is not sure: " + verdict.Reason);
        Check.Contains("main() was run and it stopped for another reason: Agni stopped the program: whole-number overflow", verdict.Reason);
    }

    private static async Task An_overflow_main_never_reaches_stays_not_sure_and_says_main_was_run(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn main() {\n    var x = 0\n    var i = 0\n    while i < 3\n        invariant i >= 0\n        decreases 3 - i\n    {\n        x -= 1\n        i += 1\n    }\n    if x < -100 {\n        print(\"{x * 4_000_000_000_000}\")\n    }\n}\n",
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        Check.True(ProvedKit.Overflows(report, "main").Any(static o => !o.Proved), "an arithmetic check in main is not proved");
        foreach (OverflowVerdict verdict in ProvedKit.Overflows(report, "main").Where(static o => !o.Proved))
        {
            Check.Contains("main() was run and it finished without breaking it, so it is not reported as broken", verdict.Reason);
        }
    }

    private static async Task A_broken_range_conversion_in_main_is_reported_broken(CancellationToken cancellationToken)
    {
        const string source =
            "type Qty = Int where value >= 1 and value <= 3\n\nrecord Batch {\n    count: Qty\n}\n\n"
            + "fn main() {\n    let raw = 0\n    let b = Batch(count: raw)\n    print(\"{b.count}\")\n}\n";
        VerificationReport report = await VerifyAsync(source, cancellationToken).ConfigureAwait(false);
        Check.True(!report.AllProved, "broken range check makes AllProved false");
        AssertVerdict range = report.RangeFits.Single();
        Check.True(range.IsBroken, "range conversion is Broken: " + range.Reason);
        Check.Equal("it fails when main() is run", range.Reason, "range reason");
        Check.Contains("a value does not fit Qty where value >= 1 and value <= 3", range.Counterexample!.Stop);
    }

    private static async Task A_false_postcondition_on_a_map_function_is_broken_when_main_stops_there(CancellationToken cancellationToken)
    {
        const string header =
            "type Qty = Int where value >= 1 and value <= 3\n\n"
            + "fn score(reading: Map<Text, Qty>) -> Int\n    ensures result >= 0\n{\n    return -1\n}\n";
        VerificationReport withoutMain = await VerifyAsync(header, cancellationToken).ConfigureAwait(false);
        PromiseVerdict direct = ProvedKit.Promise(withoutMain, "score", "ensures result >= 0");
        Check.True(direct.IsBroken && !direct.Proved, "a generated map input breaks it without main: " + direct.Reason);
        Check.Contains("reading = [:]", direct.Reason);

        VerificationReport withMain = await VerifyAsync(header + "\nfn main() {\n    let m: Map<Text, Qty> = [\"a\": 1]\n    print(\"{score(m)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict broken = ProvedKit.Promise(withMain, "score", "ensures result >= 0");
        Check.True(broken.IsBroken && !broken.Proved, "still Broken with main: " + broken.Reason);
    }

    [Test]
    private static async Task An_overflow_in_a_function_with_no_parameters_other_than_main_is_run_too(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn helper() -> Int {\n    let big = 4_000_000_000\n    return big * big\n}\n\nfn main() {\n    print(\"hi\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        OverflowVerdict verdict = ProvedKit.Overflows(report, "helper").Single();
        Check.True(verdict.IsBroken, "D-297: the overflow in helper is Broken: " + verdict.Reason);
        Check.Equal("it overflows when helper() is run", verdict.Reason, "the reason");
    }
}
