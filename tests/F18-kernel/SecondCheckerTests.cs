using System.Reflection;
using Agni.Kernel;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class SecondCheckerTests
{
    public const string AssemblyName = "Agni.Kernel.Second";

    public const string TypeName = "Agni.Kernel.Second.SecondChecker";

    private static readonly string[] Folders = [CertificateCases.Folder, CertificateCases.Version3Folder, CertificateCases.Version4Folder, CertificateCases.Version5Folder, CertificateCases.Version6Folder];

    [Test(Smoke = true)]
    private static async Task Kernel_gives_the_expected_verdict_on_every_shared_certificate(CancellationToken cancellationToken)
    {
        IReadOnlyList<CertificateCase> all = await CertificateCases.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        Check.True(all.Count >= 60, $"the shared set should hold at least 60 certificates; it holds {all.Count}");
        IReadOnlyList<CertificateCase> version5 = await CertificateCases.LoadAllAsync(CertificateCases.Version5Folder, cancellationToken).ConfigureAwait(false);
        Check.True(version5.Count == 115, $"the version 5 set should hold 115 certificates; it holds {version5.Count}");
        IReadOnlyList<CertificateCase> version6 = await CertificateCases.LoadAllAsync(CertificateCases.Version6Folder, cancellationToken).ConfigureAwait(false);
        Check.True(version6.Count == 32, $"the version 6 set should hold 32 certificates; it holds {version6.Count}");
        foreach (CertificateCase test in all.Concat(version5).Concat(version6))
        {
            CertificateCases.Expect(test, CertificateCases.Run(test));
        }
    }

    [Test]
    private static async Task Every_shared_certificate_has_its_expectation(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string folder in Folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] certificates = [.. Directory.EnumerateFiles(folder, "*.cert").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
            string[] expectations = [.. Directory.EnumerateFiles(folder, "*.expect").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
            Check.SameItems(certificates, expectations, $"certificate files and expectation files in {folder}");
            string[] others = [.. Directory.EnumerateFiles(folder)
                .Select(Path.GetFileName)
                .Where(static f => !f!.EndsWith(".cert", StringComparison.Ordinal) && !f.EndsWith(".expect", StringComparison.Ordinal))!];
            Check.SameItems([], others, $"other files in {folder}");
        }
    }

    [Test(Smoke = true)]
    private static async Task Second_checker_agrees_on_every_shared_certificate(CancellationToken cancellationToken)
    {
        Func<CertificateCase, (bool Accepted, int Step)> second = FindSecondChecker();
        var disagreements = new List<string>();
        foreach (string folder in Folders)
        {
            IReadOnlyList<CertificateCase> cases = await CertificateCases.LoadAllAsync(folder, cancellationToken).ConfigureAwait(false);
            Check.True(cases.Count > 0, $"No certificates found in {folder}");
            foreach (CertificateCase test in cases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (bool accepted, int step) = second(test);
                if (accepted != test.Accepted || step != test.Step)
                {
                    disagreements.Add($"{Path.GetFileName(folder)}/{test.Name}: expected accepted={test.Accepted} at step {test.Step}, second checker accepted={accepted} at step {step}");
                }
            }
        }

        Check.SameItems([], disagreements, "disagreements between the expectations and the second checker");
    }

    [Test(FullGate = true)]
    private static async Task Second_checker_agrees_on_random_certificates_and_planted_faults(CancellationToken cancellationToken)
    {
        Func<CertificateCase, (bool Accepted, int Step)> second = FindSecondChecker();
        await Task.Yield();
        for (int seed = 0; seed < RandomCertificateTests.LargeProblemCount; seed++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProblemPair pair = RandomCertificates.Make(seed);
            foreach (Problem problem in new[] { pair.Valid, pair.Falsified })
            {
                foreach (string certificate in RandomCertificates.Mutants(problem.Certificate, seed, RandomCertificateTests.LargeMutantCount).Prepend(problem.Certificate))
                {
                    var test = new CertificateCase($"{pair.Family} seed {seed}", problem.Goal, problem.Assumptions, certificate, ProofKernel.DefaultStepBudget, false, 0, []);
                    KernelResult kernel = CertificateCases.Run(test);
                    (bool accepted, int step) = second(test);
                    Check.True(
                        accepted == kernel.IsAccepted && step == kernel.Step,
                        $"{test.Name}: kernel {kernel.Verdict} at step {kernel.Step}, second checker accepted={accepted} at step {step}\n{certificate}");
                }
            }
        }
    }

    private static Func<CertificateCase, (bool Accepted, int Step)> FindSecondChecker()
    {
        Assembly assembly = Assembly.Load(AssemblyName);
        Type? type = assembly.GetType(TypeName);
        if (type is null)
        {
            Check.Skip($"not met (D-228): {AssemblyName} has no {TypeName} yet; it is written by another AI vendor from KERNEL-RULES.md");
        }

        MethodInfo? check = type!.GetMethod("Check", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(IReadOnlyList<string>), typeof(string), typeof(int)]);
        Check.True(check is not null, $"{TypeName} must have public static Check(string goal, IReadOnlyList<string> assumptions, string certificate, int stepBudget)");
        return test =>
        {
            object result = check!.Invoke(null, [test.Goal, test.Assumptions, test.Certificate, test.Budget])
                ?? throw new CheckFailedException($"{TypeName}.Check returned null");
            Type shape = result.GetType();
            object? accepted = shape.GetProperty("Accepted")?.GetValue(result);
            object? step = shape.GetProperty("Step")?.GetValue(result);
            Check.True(accepted is bool && step is int, $"{TypeName}.Check must return a value with bool Accepted and int Step");
            return ((bool)accepted!, (int)step!);
        };
    }
}
