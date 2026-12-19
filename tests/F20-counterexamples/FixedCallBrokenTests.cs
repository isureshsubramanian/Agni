using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class FixedCallBrokenTests
{
    private const string Root = "fn root_floor(n: Int) -> Int\n    requires n >= 0\n{\n    return n / 2\n}\n\n";

    private const string Requires = "requires n >= 0";

    [Test]
    private static async Task A_call_in_main_with_a_written_value_that_breaks_a_requires_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Root + "fn main() {\n    print(\"{root_floor(16)}\")\n    print(\"{root_floor(-1)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "root_floor", Requires);
        Check.True(verdict.IsBroken, "the requires is Broken: " + verdict.Reason);
        Counterexample found = verdict.Counterexample!;
        Check.Equal("main", found.Function, "named by the function that was run");
        Check.Equal(0, found.Inputs.Count, "main takes no inputs");
        Check.True(found.FixedCall, "a call with fixed values");
        Check.True(found.Test is null, "not a test block");
        Check.Equal("Agni stopped the program: the caller broke the promise requires n >= 0 of root_floor at f20.agni:9:13", found.Stop, "the stop seen when main was run");
        Check.Contains("the call on line 9, column 13 in main fails when main() is run", verdict.Reason);
    }

    [Test]
    private static async Task A_value_the_prover_knows_exactly_is_replayed_too(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Root + "fn main() {\n    let low = 3 - 10\n    print(\"{root_floor(low)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        Check.True(ProvedKit.Promise(report, "root_floor", Requires).IsBroken, "the requires is Broken");
    }

    [Test]
    private static async Task A_call_that_main_never_reaches_with_a_bad_value_stays_not_sure_and_says_main_was_run(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            Root + "fn main() {\n    var x = 0\n    var i = 0\n    while i < 3\n        invariant i >= 0\n        decreases 3 - i\n    {\n        x -= 1\n        i += 1\n    }\n    if x < -100 {\n        print(\"{root_floor(x)}\")\n    }\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "root_floor", Requires, "main() was run and it finished without breaking it, so it is not reported as broken");
    }

    [Test]
    private static async Task A_main_that_stops_earlier_for_another_reason_is_not_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            Root + "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\nfn main() {\n    print(\"{boom(3_000_000)}\")\n    print(\"{root_floor(-1)}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "root_floor", Requires, "main() was run and it stopped for another reason");
    }

    [Test]
    private static async Task A_main_that_calls_dotnet_is_not_run(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n" + Root + "fn main() {\n    print(\"{root_floor(-1 - Abs(-3))}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "root_floor", Requires, "main() was not run, because it calls .NET");
    }

    [Test]
    private static async Task A_caller_with_inputs_is_run_with_its_own_counterexample_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Root + "fn caller(x: Int) -> Int {\n    return root_floor(-1) + x\n}\n\nfn main() {\n    print(\"{root_floor(4)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "root_floor", Requires, "x = 0");
        Check.True(!verdict.Counterexample!.FixedCall, "inputs were made for the caller");
    }

    [Test]
    private static async Task A_written_list_item_that_breaks_a_forall_is_broken_when_main_stops_there(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn total(prices: List<Int>) -> Int\n    requires forall p in prices: p >= 0\n{\n    return prices.length\n}\n\nfn main() {\n    print(\"{total([3, -4])}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        Check.True(ProvedKit.Promise(report, "total", "requires forall p in prices: p >= 0").IsBroken, "the requires is Broken");
    }

    [Test]
    private static async Task Verify_save_adds_nothing_for_a_broken_call_in_main_and_compiled_confirms_it(CancellationToken cancellationToken)
    {
        string source = Root + "fn main() {\n    print(\"{root_floor(-1)}\")\n}\n";
        using CliKit kit = CliKit.Open("d287-fixed-call");
        await kit.WriteAsync("root.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "root.agni", "--save").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
        Check.Contains(
            "Broken    root_floor  requires n >= 0\n          the call on line 8, column 13 in main fails when main() is run\n          Agni stopped the program: the caller broke the promise requires n >= 0 of root_floor at root.agni:8:13\n",
            result.Output);
        Check.Contains("Compiled confirmation:", result.Output);
        Check.Equal(source, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "root.agni"), cancellationToken).ConfigureAwait(false), "the file is unchanged");
    }
}
