using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class TestBlockBrokenTests
{
    private const string Guarded = "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n\n";

    [Test]
    private static async Task A_test_block_that_breaks_a_requires_is_broken_and_named_by_the_test(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Guarded + "test \"uses g\" {\n    let y = g(-1)\n    assert y == -1\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "g", "requires x >= 0");
        Check.True(verdict.IsBroken, "the requires is Broken: " + verdict.Reason);
        Counterexample found = verdict.Counterexample!;
        Check.Equal("uses g", found.Test, "the test that breaks it");
        Check.Equal("test \"uses g\"", found.Function, "named by the test");
        Check.Equal(0, found.Inputs.Count, "a test block takes no inputs");
        Check.Equal("Agni stopped the program: the caller broke the promise requires x >= 0 of g at f20.agni:12:13", found.Stop, "the stop seen when the test was run");
        Check.Contains("the call on line 12, column 13 in test \"uses g\" fails when the test is run", verdict.Reason);
    }

    [Test(Smoke = true)]
    private static async Task Unconfirmed_calls_in_test_blocks_stay_not_sure(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Reason)[] cases =
        [
            ("earlier overflow",
                Guarded + "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\ntest \"uses g\" {\n    let z = boom(3_000_000)\n    let y = g(-1)\n    assert y == z\n}\n",
                "the test was run and it stopped for another reason"),
            ("requires holds",
                Guarded + "fn twist(n: Int) -> Int {\n    return n * n - 3\n}\n\ntest \"uses g\" {\n    let y = g(twist(4))\n    assert y == 13\n}\n",
                "the test was run and it finished without breaking it, so it is not reported as broken"),
            ("foreign call",
                "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n" + Guarded + "test \"uses g\" {\n    let y = g(-1 - Abs(-3))\n    assert y == -4\n}\n",
                "the test was not run, because it calls .NET"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                NotSure(report, "g", "requires x >= 0", row.Reason);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }
}
