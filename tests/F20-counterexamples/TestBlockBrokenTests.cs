using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class TestBlockBrokenTests
{
    private const string Guarded = "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Test_block_call_verdicts(CancellationToken cancellationToken)
    {
        const string Requires = "requires x >= 0";
        (string Label, string Source, string? NotSureReason)[] cases =
        [
            ("confirmed requires",
                Guarded + "test \"uses g\" {\n    let y = g(-1)\n    assert y == -1\n}\n",
                null),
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
            await TestRows.RunAsync(row.Label, async token =>
            {
                VerificationReport report = await VerifyAsync(row.Source, token).ConfigureAwait(false);
                if (row.NotSureReason is string reason)
                {
                    NotSure(report, "g", Requires, reason);
                }
                else
                {
                    CheckBrokenTestCall(ProvedKit.Promise(report, "g", Requires));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void CheckBrokenTestCall(PromiseVerdict verdict)
    {
        Check.True(verdict.IsBroken, "the requires is Broken: " + verdict.Reason);
        Counterexample found = verdict.Counterexample!;
        Check.Equal("uses g", found.Test, "the test that breaks it");
        Check.Equal("test \"uses g\"", found.Function, "named by the test");
        Check.Equal(0, found.Inputs.Count, "a test block takes no inputs");
        Check.Equal("Agni stopped the program: the caller broke the promise requires x >= 0 of g at f20.agni:12:13", found.Stop, "the stop seen when the test was run");
        Check.Contains("the call on line 12, column 13 in test \"uses g\" fails when the test is run", verdict.Reason);
    }
}
