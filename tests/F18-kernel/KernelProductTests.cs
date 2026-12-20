using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelProductTests
{
    [Test(Smoke = true)]
    private static async Task Kernel_gives_the_expected_verdict_on_every_version_3_certificate(CancellationToken cancellationToken)
    {
        IReadOnlyList<CertificateCase> all = await CertificateCases.LoadAllAsync(CertificateCases.Version3Folder, cancellationToken).ConfigureAwait(false);
        Check.True(all.Count >= 25, $"the version 3 set should hold at least 25 certificates; it holds {all.Count}");
        foreach (CertificateCase test in all)
        {
            CertificateCases.Expect(test, CertificateCases.Run(test));
        }
    }

    [Test]
    private static async Task Kernel_gives_the_expected_verdict_on_every_version_4_certificate(CancellationToken cancellationToken)
    {
        string folder = CertificateCases.Version4Folder;
        string[] certificates = [.. Directory.EnumerateFiles(folder, "*.cert").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
        string[] expectations = [.. Directory.EnumerateFiles(folder, "*.expect").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
        Check.SameItems(certificates, expectations, "version 4 certificate files and expectation files");
        string[] shared = [.. certificates.Where(n => File.Exists(Path.Combine(CertificateCases.Folder, n + ".cert")) || File.Exists(Path.Combine(CertificateCases.Version3Folder, n + ".cert")))!];
        Check.SameItems([], shared, "names in both the version 4 set and an older set");
        string[] newRules = ["plin", "mul", "sq", "divt", "bits", "mask", "field", "shift", "eval", "cases"];
        IReadOnlyList<CertificateCase> all = await CertificateCases.LoadAllAsync(folder, cancellationToken).ConfigureAwait(false);
        Check.True(all.Count >= 100, $"the version 4 set should hold at least 100 certificates; it holds {all.Count}");
        foreach (CertificateCase test in all)
        {
            Check.True(test.Pending.All(r => newRules.Contains(r, StringComparer.Ordinal)), $"{test.Name}: pending names only rules new in version 4");
            CertificateCases.Expect(test, CertificateCases.Run(test));
        }
    }

    [Test]
    private static async Task Every_version_3_certificate_has_its_expectation_and_no_name_is_shared(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] certificates = [.. Directory.EnumerateFiles(CertificateCases.Version3Folder, "*.cert").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
        string[] expectations = [.. Directory.EnumerateFiles(CertificateCases.Version3Folder, "*.expect").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];
        Check.SameItems(certificates, expectations, "version 3 certificate files and expectation files");
        string[] shared = [.. certificates.Where(n => File.Exists(Path.Combine(CertificateCases.Folder, n + ".cert")))!];
        Check.SameItems([], shared, "names in both the shared set and the version 3 set");
    }

    [Test]
    private static async Task Mulbound_accepts_the_corners_of_mixed_negative_and_positive_ranges(CancellationToken cancellationToken)
    {
        await Task.Yield();
        long[] edges = [-1_000_000, -7, -1, 0, 1, 5, 1_000_000];
        foreach (long l in edges)
        {
            foreach (long h in edges.Where(h => h >= l))
            {
                foreach (long m in edges)
                {
                    foreach (long k in edges.Where(k => k >= m))
                    {
                        long[] corners = [l * m, l * k, h * m, h * k];
                        long least = corners.Min();
                        long most = corners.Max();
                        Accepts(l, h, m, k, least, most);
                        Refuses(l, h, m, k, least + 1, most);
                        Refuses(l, h, m, k, least, most - 1);
                        Refuses(l, h, m, k, least - 1, most);
                        Refuses(l, h, m, k, least, most + 1);
                    }
                }
            }
        }
    }

    [Test]
    private static async Task Mulbound_checks_every_value_in_small_ranges_against_its_limits(CancellationToken cancellationToken)
    {
        await Task.Yield();
        for (int l = -3; l <= 3; l++)
        {
            for (int h = l; h <= 3; h++)
            {
                for (int m = -3; m <= 3; m++)
                {
                    for (int k = m; k <= 3; k++)
                    {
                        int[] corners = [l * m, l * k, h * m, h * k];
                        for (int a = l; a <= h; a++)
                        {
                            for (int b = m; b <= k; b++)
                            {
                                Check.True(corners.Min() <= a * b && a * b <= corners.Max(), $"{a} * {b} lies within the corners of [{l}, {h}] x [{m}, {k}]");
                            }
                        }

                        Check.True(corners.Min() == Enumerable.Range(l, h - l + 1).SelectMany(a => Enumerable.Range(m, k - m + 1).Select(b => a * b)).Min(), "the smallest corner is reached");
                    }
                }
            }
        }
    }

    [Test]
    private static async Task Mulbound_charges_its_work_and_the_limit_holds_with_many_steps(CancellationToken cancellationToken)
    {
        await Task.Yield();
        int count = (int)(ProofKernel.LinWorkLimit / ProofKernel.MulboundWork);
        string within = Many(count);
        KernelResult accepted = ProofKernel.Check("false", ["(<= 0 v)", "(<= v 1)", "p", "(not p)"], within, ProofKernel.MaxStepBudget);
        Check.True(accepted.IsAccepted, $"{count} mulbound steps use exactly the work limit: {accepted.Reason}");
        KernelResult refused = ProofKernel.Check("false", ["(<= 0 v)", "(<= v 1)", "p", "(not p)"], Many(count + 1), ProofKernel.MaxStepBudget);
        Check.True(!refused.IsAccepted && refused.Step == count + 3 && refused.Reason.Contains("lin work limit", StringComparison.Ordinal), $"one more mulbound step passes the work limit: {refused.Verdict} at step {refused.Step}: {refused.Reason}");
    }

    private static string Many(int count)
    {
        var builder = new System.Text.StringBuilder("agni-certificate 1\n1 hyp 1 : (<= 0 v)\n2 hyp 2 : (<= v 1)\n");
        for (int i = 0; i < count; i++)
        {
            builder.Append(i + 3).Append(" mulbound #1 #2 #1 #2 : (and (<= 0 (* v v)) (<= (* v v) 1))\n");
        }

        builder.Append(count + 3).Append(" hyp 3 : p\n").Append(count + 4).Append(" hyp 4 : (not p)\n");
        builder.Append(count + 5).Append(" contra #").Append(count + 3).Append(" #").Append(count + 4).Append(" : false\n");
        return builder.ToString();
    }

    private static void Accepts(long l, long h, long m, long k, long least, long most)
    {
        KernelResult result = Run(l, h, m, k, least, most);
        Check.True(result.IsAccepted, $"[{l}, {h}] x [{m}, {k}] gives [{least}, {most}]: {result.Reason}");
    }

    private static void Refuses(long l, long h, long m, long k, long least, long most)
    {
        KernelResult result = Run(l, h, m, k, least, most);
        Check.True(!result.IsAccepted && result.Step == 5, $"[{l}, {h}] x [{m}, {k}] does not give [{least}, {most}]: {result.Verdict} at step {result.Step}");
    }

    private static KernelResult Run(long l, long h, long m, long k, long least, long most)
    {
        string[] assumptions = [$"(<= {l} a)", $"(<= a {h})", $"(<= {m} b)", $"(<= b {k})"];
        string certificate = "agni-certificate 1\n1 hyp 1 : " + assumptions[0] + "\n2 hyp 2 : " + assumptions[1] + "\n3 hyp 3 : " + assumptions[2] + "\n4 hyp 4 : " + assumptions[3]
            + $"\n5 mulbound #1 #2 #3 #4 : (and (<= {least} (* a b)) (<= (* a b) {most}))\n6 goal : (not (<= (* a b) {most}))\n7 and-elim #5 : (<= (* a b) {most})\n8 lin #6 1 #7 1 : false\n";
        return ProofKernel.Check($"(<= (* a b) {most})", assumptions, certificate);
    }
}
