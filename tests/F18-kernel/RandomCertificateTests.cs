using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class RandomCertificateTests
{
    public const int LargeProblemCount = 5_000;

    public const int LargeMutantCount = 40;

    [Test(FullGate = true)]
    private static Task Random_valid_certificates_and_planted_faults_large_set(CancellationToken cancellationToken) =>
        RunAsync(0, LargeProblemCount, LargeMutantCount, cancellationToken);

    [Test(FullGate = true)]
    private static Task Random_valid_certificates_and_planted_faults_small_sample(CancellationToken cancellationToken) =>
        RunAsync(1_000_000, 40, 10, cancellationToken);

    private static async Task RunAsync(int firstSeed, int problems, int mutantsEach, CancellationToken cancellationToken)
    {
        await Task.Yield();
        for (int seed = firstSeed; seed < firstSeed + problems; seed++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProblemPair pair = RandomCertificates.Make(seed);
            KernelResult valid = Run(pair.Valid, pair.Valid.Certificate);
            Check.True(valid.IsAccepted, $"{pair.Family} seed {seed}: a valid certificate was refused at step {valid.Step}: {valid.Reason}\n{pair.Valid.Certificate}");

            KernelResult falsified = Run(pair.Falsified, pair.Falsified.Certificate);
            Check.True(!falsified.IsAccepted, $"{pair.Family} seed {seed}: a certificate for a false goal was accepted\n{pair.Falsified.Goal}\n{pair.Falsified.Certificate}");

            foreach (string mutant in RandomCertificates.Mutants(pair.Valid.Certificate, seed, mutantsEach))
            {
                Run(pair.Valid, mutant);
            }

            foreach (string mutant in RandomCertificates.Mutants(pair.Falsified.Certificate, seed + 7, mutantsEach))
            {
                KernelResult result = Run(pair.Falsified, mutant);
                Check.True(!result.IsAccepted, $"{pair.Family} seed {seed}: a planted fault proved a false goal\n{pair.Falsified.Goal}\n{mutant}");
            }
        }
    }

    private static KernelResult Run(Problem problem, string certificate) =>
        ProofKernel.Check(problem.Goal, problem.Assumptions, certificate);
}
