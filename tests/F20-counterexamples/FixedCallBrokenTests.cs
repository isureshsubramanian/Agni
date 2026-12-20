using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class FixedCallBrokenTests
{
    private const string Root = "fn root_floor(n: Int) -> Int\n    requires n >= 0\n{\n    return n / 2\n}\n\n";

    private const string Requires = "requires n >= 0";

    [Test]
    private static Task Fixed_main_call_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("written integer", A_call_in_main_with_a_written_value_that_breaks_a_requires_is_broken),
                ("computed integer and list", Fixed_call_values_replay_broken_requires),
                ("unconfirmed calls", Unconfirmed_calls_in_main_stay_not_sure),
            ],
            cancellationToken);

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

    private static async Task Fixed_call_values_replay_broken_requires(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise)[] cases =
        [
            ("computed integer",
                Root + "fn main() {\n    let low = 3 - 10\n    print(\"{root_floor(low)}\")\n}\n",
                "root_floor", Requires),
            ("written list item",
                "fn total(prices: List<Int>) -> Int\n    requires forall p in prices: p >= 0\n{\n    return prices.length\n}\n\nfn main() {\n    print(\"{total([3, -4])}\")\n}\n",
                "total", "requires forall p in prices: p >= 0"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                Check.True(ProvedKit.Promise(report, row.Function, row.Promise).IsBroken, "the requires is Broken");
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Unconfirmed_calls_in_main_stay_not_sure(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Reason)[] cases =
        [
            ("unreached call",
                Root + "fn main() {\n    var x = 0\n    var i = 0\n    while i < 3\n        invariant i >= 0\n        decreases 3 - i\n    {\n        x -= 1\n        i += 1\n    }\n    if x < -100 {\n        print(\"{root_floor(x)}\")\n    }\n}\n",
                "main() was run and it finished without breaking it, so it is not reported as broken"),
            ("earlier overflow",
                Root + "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\nfn main() {\n    print(\"{boom(3_000_000)}\")\n    print(\"{root_floor(-1)}\")\n}\n",
                "main() was run and it stopped for another reason"),
            ("foreign call",
                "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n" + Root + "fn main() {\n    print(\"{root_floor(-1 - Abs(-3))}\")\n}\n",
                "main() was not run, because it calls .NET"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                NotSure(report, "root_floor", Requires, row.Reason);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task A_caller_with_inputs_is_run_with_its_own_counterexample_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Root + "fn caller(x: Int) -> Int {\n    return root_floor(-1) + x\n}\n\nfn main() {\n    print(\"{root_floor(4)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "root_floor", Requires, "x = 0");
        Check.True(!verdict.Counterexample!.FixedCall, "inputs were made for the caller");
    }
}
