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
    private static async Task Check_and_contracts_do_not_run_main_to_confirm_a_broken_call(CancellationToken cancellationToken)
    {
        VerificationReport report = await CheckAsync(Root + "fn main() {\n    print(\"{root_floor(-1)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "root_floor", Requires);
        Check.True(!verdict.IsBroken && !verdict.Proved, "not sure without running main: " + verdict.Reason);
        Check.True(!verdict.Reason.Contains("main() was", StringComparison.Ordinal), "main was not run: " + verdict.Reason);
    }

    [Test]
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

    [Test]
    private static async Task A_division_by_zero_in_main_is_broken_when_running_main_stops_there(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync("fn main() {\n    let d = 3 - 3\n    print(\"{10 / d}\")\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowVerdict? verdict = ProvedKit.Overflows(report, "main").FirstOrDefault(static o => !o.Proved);
        Check.True(verdict is { IsBroken: true }, "the division is Broken: " + verdict?.Reason);
        Check.Equal("it divides by zero when main() is run", verdict!.Reason, "the reason");
        Check.Contains("division by zero", verdict.Counterexample!.Stop);
    }

    [Test]
    private static async Task An_overflow_in_main_is_not_run_by_check(CancellationToken cancellationToken)
    {
        VerificationReport report = await CheckAsync(Square, cancellationToken).ConfigureAwait(false);
        OverflowVerdict verdict = ProvedKit.Overflows(report, "main")[0];
        Check.True(!verdict.IsBroken && !verdict.Proved, "not sure");
        Check.True(!verdict.Reason.Contains("main() was", StringComparison.Ordinal), "main was not run: " + verdict.Reason);
    }

    [Test]
    private static async Task An_overflow_after_main_stops_for_another_reason_stays_not_sure(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\nfn main() {\n    let b = 5_000_000_000\n    print(\"{boom(3_000_000)}\")\n    print(\"{b * b}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        OverflowVerdict verdict = ProvedKit.Overflows(report, "main")[0];
        Check.True(!verdict.IsBroken && !verdict.Proved, "the overflow is not sure: " + verdict.Reason);
        Check.Contains("main() was run and it stopped for another reason: Agni stopped the program: whole-number overflow", verdict.Reason);
    }

    [Test]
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

    [Test]
    private static async Task Verify_compiled_confirms_an_overflow_in_main_and_save_adds_nothing(CancellationToken cancellationToken)
    {
        string source = "fn main() {\n    let big = 4_000_000_000\n    print(\"{big * big}\")\n}\n";
        using CliKit kit = CliKit.Open("d289-main-overflow");
        await kit.WriteAsync("big.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "big.agni", "--save").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
        Check.Contains("it overflows when main() is run\n          Agni stopped the program: whole-number overflow in 4000000000 * 4000000000 at big.agni:3:17\n", result.Output);
        Check.Contains("Compiled confirmation:", result.Output);
        Check.Equal(source, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "big.agni"), cancellationToken).ConfigureAwait(false), "the file is unchanged");
    }
}
