using System.Globalization;
using Agni.Kernel;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal sealed record CertificateCase(
    string Name,
    string Goal,
    IReadOnlyList<string> Assumptions,
    string Certificate,
    int Budget,
    bool Accepted,
    int Step);

internal static class CertificateCases
{
    public static string Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates");

    public static string Version3Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates-v3");

    public static KernelResult Run(CertificateCase test) =>
        ProofKernel.Check(test.Goal, test.Assumptions, test.Certificate, test.Budget);

    public static async Task ExpectAsync(CancellationToken cancellationToken, params string[] names)
    {
        foreach (string name in names)
        {
            CertificateCase test = await LoadAsync(name, cancellationToken).ConfigureAwait(false);
            Expect(test, Run(test));
        }
    }

    public static void Expect(CertificateCase test, KernelResult result)
    {
        string verdict = test.Accepted ? "accepted" : "refused";
        Check.True(
            result.IsAccepted == test.Accepted && result.Step == test.Step,
            $"{test.Name}: expected {verdict} at step {test.Step} but the kernel said {result.Verdict} at step {result.Step}: {result.Reason}");
    }

    public static Task<IReadOnlyList<CertificateCase>> LoadAllAsync(CancellationToken cancellationToken) =>
        LoadAllAsync(Folder, cancellationToken);

    public static async Task<IReadOnlyList<CertificateCase>> LoadAllAsync(string folder, CancellationToken cancellationToken)
    {
        var all = new List<CertificateCase>();
        foreach (string file in Directory.EnumerateFiles(folder, "*.expect").Order(StringComparer.Ordinal))
        {
            all.Add(await LoadAsync(folder, Path.GetFileNameWithoutExtension(file), cancellationToken).ConfigureAwait(false));
        }

        return all;
    }

    public static Task<CertificateCase> LoadAsync(string name, CancellationToken cancellationToken) =>
        LoadAsync(Folder, name, cancellationToken);

    public static async Task<CertificateCase> LoadAsync(string folder, string name, CancellationToken cancellationToken)
    {
        string certificate = await File.ReadAllTextAsync(Path.Combine(folder, name + ".cert"), cancellationToken).ConfigureAwait(false);
        string expect = await File.ReadAllTextAsync(Path.Combine(folder, name + ".expect"), cancellationToken).ConfigureAwait(false);
        string? verdict = null;
        string? goal = null;
        int? step = null;
        int budget = ProofKernel.DefaultStepBudget;
        var assumptions = new List<string>();
        foreach (string line in expect.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(": ", StringComparison.Ordinal);
            Check.True(colon > 0, $"{name}.expect: '{line}' is not 'key: value'");
            string key = line[..colon];
            string value = line[(colon + 2)..];
            switch (key)
            {
                case "verdict":
                    verdict = value;
                    break;
                case "step":
                    step = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
                    break;
                case "goal":
                    goal = value;
                    break;
                case "assumption":
                    assumptions.Add(value);
                    break;
                case "budget":
                    budget = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
                    break;
                default:
                    Check.Fail($"{name}.expect: unknown key '{key}'");
                    break;
            }
        }

        Check.True(verdict is "accepted" or "refused", $"{name}.expect: verdict must be accepted or refused");
        Check.True(goal is not null && step is not null, $"{name}.expect: goal and step are required");
        return new CertificateCase(name, goal!, assumptions, certificate, budget, verdict == "accepted", step!.Value);
    }
}
