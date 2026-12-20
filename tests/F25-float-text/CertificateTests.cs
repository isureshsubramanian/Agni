using Agni.Kernel;
using Agni.Kernel.Second;
using Agni.Tests.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.FloatText;

internal static class CertificateTests
{
    [Test]
    private static async Task Decimal_and_text_certificates_keep_the_expected_verdicts(CancellationToken cancellationToken)
    {
        (string Fixture, bool Accepted)[] rows =
        [
            ("eval-fused-multiply-add-refuse", false),
            ("eval-nan-result-refuse", false),
            ("fround-error-2p52-refuse", false),
            ("fround-fadd-accept", true),
            ("tjoin-length-plus-one-refuse", false),
            ("text-without-length-refuse", false),
            ("text-unguarded-forall-refuse", false),
            ("ttrans-swapped-refuse", false),
            ("eval-tlen-emoji-utf16-refuse", false),
            ("eval-text-too-long-refuse", false),
            ("fnear-midpoint-k1-accept", true),
        ];
        foreach (var (fixture, accepted) in rows)
        {
            CertificateCase test = await CertificateCases.LoadAsync(
                CertificateCases.Version5Folder, fixture, cancellationToken).ConfigureAwait(false);
            KernelResult result = CertificateCases.Run(test);
            Check.Equal(accepted, result.IsAccepted, fixture + ": " + result.Reason);
            Check.Equal(test.Step, result.Step, fixture);
        }
    }

    [Test(FullGate = true)]
    private static async Task Decimal_and_text_certificate_mutations_agree_between_checkers(CancellationToken cancellationToken)
    {
        IReadOnlyList<CertificateCase> fixtures = await CertificateCases.LoadAllAsync(
            CertificateCases.Version5Folder, cancellationToken).ConfigureAwait(false);
        var random = new Random(25_713);
        foreach (CertificateCase fixture in fixtures)
        {
            foreach (string mutant in RandomCertificates.Mutants(fixture.Certificate, random.Next(), 40))
            {
                cancellationToken.ThrowIfCancellationRequested();
                KernelResult first = ProofKernel.Check(fixture.Goal, fixture.Assumptions, mutant, fixture.Budget);
                SecondResult second = SecondChecker.Check(fixture.Goal, fixture.Assumptions, mutant, fixture.Budget);
                Check.Equal(first.IsAccepted, second.Accepted, fixture.Name + "\n" + mutant);
            }
        }
    }

    [Test]
    private static Task Signed_zeros_cannot_be_equated_as_bit_patterns(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Goal = "(= (bxor 0 -9223372036854775808) 0)";
        string certificate = $"{ProofKernel.Header}\n1 goal : (not {Goal})\n"
            + $"2 eval (bxor 0 -9223372036854775808) : {Goal}\n3 contra #2 #1 : false\n";
        KernelResult result = ProofKernel.Check(Goal, [], certificate);
        Check.True(!result.IsAccepted && result.Step == 2, result.Reason);
        return Task.CompletedTask;
    }
}
