using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedSampleTests
{
    [Test(Smoke = true)]
    private static Task Sample_program_proofs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("design example", The_design_example_is_proved_with_no_proof_lines),
                ("shop sample", Every_promise_of_the_shop_sample_is_proved),
            ],
            cancellationToken);

    private static async Task The_design_example_is_proved_with_no_proof_lines(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await SampleAsync("total", cancellationToken).ConfigureAwait(false), cancellationToken);
        IsProved(report, "total_cents", "ensures result == quantity * unit_price_cents");
        IsProved(report, "total_cents", "requires quantity >= 1 and quantity <= 1000");
        EveryProofPassesTheKernel(report);
    }

    private static async Task Every_promise_of_the_shop_sample_is_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await SampleAsync("shop", cancellationToken).ConfigureAwait(false), cancellationToken);
        foreach (PromiseVerdict verdict in report.Promises)
        {
            Check.True(verdict.Proved, verdict.Function + ": " + verdict.Promise.Text + " is not sure: " + verdict.Reason);
        }

        EveryProofPassesTheKernel(report);
    }
}
