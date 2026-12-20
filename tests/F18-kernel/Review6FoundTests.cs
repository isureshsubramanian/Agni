using System.Diagnostics;
using System.Globalization;
using System.Text;
using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class Review6FoundTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Test(FullGate = true)]
    private static async Task Many_cheap_lin_steps_citing_one_big_fact_finish_quickly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string sum = Balanced(0, 20_000);
        var text = new StringBuilder();
        text.Append(ProofKernel.Header).Append('\n');
        text.Append("1 assume : (< ").Append(sum).Append(" 0)\n");
        text.Append("2 assume : (= ").Append(sum).Append(" 0)\n");
        int last = 2;
        for (int i = 0; i < 3_000; i++)
        {
            last++;
            text.Append(last.ToString(CultureInfo.InvariantCulture)).Append(" lin #1 1 #2 -1 : false\n");
        }

        long charge = 2 * (1 + 20_000);
        Expect(text.ToString(), "about 0.8 MB of certificate", 3 + (int)(ProofKernel.LinWorkLimit / charge));
    }

    [Test(FullGate = true)]
    private static async Task One_lin_step_citing_a_big_fact_many_times_finishes_quickly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string sum = Balanced(0, 4_000);
        var text = new StringBuilder();
        text.Append(ProofKernel.Header).Append('\n');
        text.Append("1 assume : (<= ").Append(sum).Append(" 0)\n");
        text.Append("2 lin");
        for (int i = 0; i < 40_000; i++)
        {
            text.Append(" #1 1");
        }

        text.Append(" : false\n");
        Expect(text.ToString(), "about 0.25 MB of certificate", 2);
    }

    [Test(FullGate = true)]
    private static async Task Lin_steps_adding_huge_coefficients_finish_quickly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string big = "9" + new string('7', 999);
        string scaled = "(* " + big + " (* " + big + " " + Balanced(0, 20_000) + "))";
        var text = new StringBuilder();
        text.Append(ProofKernel.Header).Append('\n');
        text.Append("1 assume : (< ").Append(scaled).Append(" 0)\n");
        text.Append("2 assume : (= ").Append(scaled).Append(" 0)\n");
        int last = 2;
        for (int i = 0; i < 3_000; i++)
        {
            last++;
            text.Append(last.ToString(CultureInfo.InvariantCulture)).Append(" lin #1 ").Append(big).Append(" #2 -").Append(big).Append(" : false\n");
        }

        long charge = 2 * (1 + 20_000);
        Expect(text.ToString(), "about 6 MB of certificate with 2000-digit coefficients", 3 + (int)(ProofKernel.LinWorkLimit / charge));
    }

    private static void Expect(string certificate, string what, int refusedStep)
    {
        Check.True(certificate.Length < ProofKernel.MaxCertificateChars, "the certificate is within the size cap");
        var watch = Stopwatch.StartNew();
        KernelResult result = ProofKernel.Check("false", [], certificate);
        watch.Stop();
        Check.True(
            !result.IsAccepted && result.Step == refusedStep && result.Reason.Contains("lin work limit", StringComparison.Ordinal),
            $"{what}: expected a refusal by the lin work limit at step {refusedStep} but the kernel said {result.Verdict} at step {result.Step}: {result.Reason}");
        Check.True(
            watch.Elapsed < Limit,
            $"{what} within every limit took {watch.Elapsed.TotalSeconds:F1} s to check ({result.Verdict} at step {result.Step}); lin work is not bounded by the step budget (D-226)");
    }

    private static string Balanced(int low, int high)
    {
        if (high - low == 1)
        {
            return "a" + low.ToString(CultureInfo.InvariantCulture);
        }

        int middle = (low + high) / 2;
        return "(+ " + Balanced(low, middle) + " " + Balanced(middle, high) + ")";
    }
}
