using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class Review24FoundTests
{
    [Test(FullGate = true)]
    private static async Task Review24_a_run_that_stops_at_the_promise_shift_itself_is_not_called_another_reason(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync("fn f(x: Int) -> Int\n    ensures (result << 62) != 7\n{\n    return x\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = Agni.Tests.Proved.ProvedKit.Promise(report, "f", "ensures (result << 62) != 7");
        Check.True(!verdict.Proved, "the promise is not Proved");
        Check.True(verdict.IsBroken || !verdict.Reason.Contains("stopped for another reason", StringComparison.Ordinal), "the run stopped at this promise's own '<<', so it is not 'another reason': " + verdict.Reason);
    }
}
