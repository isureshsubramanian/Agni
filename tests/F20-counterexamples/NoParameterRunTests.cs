using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class NoParameterRunTests
{
    private const string Helper = "fn helper() -> Int {\n    let d = 3 - 3\n    return 10 / d\n}\n\nfn main() {\n    print(\"hi\")\n}\n";

    private const string Value = "fn main() {\n    let f = fn() -> Int {\n        let big = 4_000_000_000\n        return big * big\n    }\n    print(\"{f()}\")\n}\n";

    private const string Loop =
        "fn main() {\n    var s = Set([1, 2])\n    mut s.add(3)\n    let n = s.length\n    print(\"{n + 9_223_372_036_854_775_800}\")\n}\n";

    [Test]
    private static Task Parameterless_runtime_stops(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("division by zero", A_division_by_zero_in_a_function_with_no_parameters_is_broken_when_running_it_stops_there),
                ("overflow in a function value", An_overflow_in_a_function_value_with_no_parameters_is_broken_and_named_by_where_it_is_made),
                ("shared replay across proof passes", The_plain_and_bounded_passes_share_one_run_per_function),
                ("compiled verdict and note", Verify_compiled_keeps_a_broken_function_value_broken_with_a_note),
            ],
            cancellationToken);

    private static async Task A_division_by_zero_in_a_function_with_no_parameters_is_broken_when_running_it_stops_there(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Helper, cancellationToken).ConfigureAwait(false);
        OverflowVerdict? verdict = ProvedKit.Overflows(report, "helper").FirstOrDefault(static o => !o.Proved);
        Check.True(verdict is { IsBroken: true }, "the division is Broken: " + verdict?.Reason);
        Check.Equal("it divides by zero when helper() is run", verdict!.Reason, "the reason");
        Check.True(verdict.Counterexample!.FixedCall, "found by running helper");
    }

    [Test]
    private static async Task Check_does_not_run_a_function_with_no_parameters(CancellationToken cancellationToken)
    {
        VerificationReport report = await CheckAsync(Helper, cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        Check.True(report.Overflows.All(static o => !o.Reason.Contains("helper() was", StringComparison.Ordinal)), "helper was not run");
    }

    private static async Task An_overflow_in_a_function_value_with_no_parameters_is_broken_and_named_by_where_it_is_made(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Value, cancellationToken).ConfigureAwait(false);
        OverflowVerdict? verdict = report.Overflows.FirstOrDefault(static o => o.IsBroken);
        Check.True(verdict is not null, "the overflow in the function value is Broken: " + string.Join("; ", report.Overflows.Select(static o => o.Reason)));
        Check.Equal("it overflows when the function value made on line 2 is run", verdict!.Reason, "the reason");
        Check.True(!verdict.Reason.Contains('$', StringComparison.Ordinal), "no internal name");
    }

    private static async Task The_plain_and_bounded_passes_share_one_run_per_function(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(Loop, "f20.agni");
        var runs = new ReplayRuns();
        VerificationReport plain = await Counterexamples.VerifyAsync(program, runMain: true, runs, null, cancellationToken).ConfigureAwait(false);
        Check.True(plain.Overflows.Any(static o => o.Reason.Contains("main() was run", StringComparison.Ordinal)), "main was run in the plain pass: "
            + string.Join("; ", plain.Overflows.Select(static o => o.Reason)));
        Check.Equal(1, runs.Made, "one run of main in the plain pass");
        BoundedRun? shared = await BoundedChecks.RunAsync(program, plain, 4, runMain: true, runs, null, cancellationToken).ConfigureAwait(false);
        Check.True(shared is not null, "the bounded pass ran");
        Check.Equal(1, runs.Made, "the bounded pass used the run of main from the plain pass");
        var fresh = new ReplayRuns();
        BoundedRun? alone = await BoundedChecks.RunAsync(program, plain, 4, runMain: true, fresh, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, fresh.Made, "without sharing, the bounded pass runs main again: " + string.Join("; ", alone!.Report.Results.Select(static r => r.Obligation.Kind + " " + r.Proved + " " + r.Reason)));
        Check.Equal(
            string.Join("\n", alone!.Report.Results.Select(static r => r.Proved + " " + r.Reason)),
            string.Join("\n", shared!.Report.Results.Select(static r => r.Proved + " " + r.Reason)),
            "sharing does not change any result");
    }

    private static async Task Verify_compiled_keeps_a_broken_function_value_broken_with_a_note(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d293-function-value");
        await kit.WriteAsync("value.agni", Value, cancellationToken).ConfigureAwait(false);
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "value.agni").ConfigureAwait(false);
        Check.Equal(1, plain.ExitCode, "Broken fails verify. " + plain.Error);
        foreach (string flag in (string[])["--compiled", "--save"])
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "value.agni", flag).ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, flag + ": still Broken. " + result.Error);
            Check.Contains("Broken    the function value made on line 2  '*' at line 4", result.Output);
            Check.Contains("this could not be confirmed in compiled code or saved as a test, because a test cannot call the function value made on line 2 by name", result.Output);
            Check.Equal(Value, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "value.agni"), cancellationToken).ConfigureAwait(false), flag + ": the file is unchanged");
        }

        ProcessResult json = await kit.AgniAsync(cancellationToken, "verify", "value.agni", "--compiled", "--json").ConfigureAwait(false);
        Check.Contains("\"note\":\"this could not be confirmed in compiled code", json.Output);
    }
}
