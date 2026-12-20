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
    int Step,
    IReadOnlyList<string> Pending);

internal static class CertificateCases
{
    public static string Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates");

    public static string Version3Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates-v3");

    public static string Version4Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates-v4");

    public static string Version5Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates-v5");

    public static string Version6Folder => Path.Combine(Repo.Root, "tests", "F18-kernel", "Certificates-v6");

    public static KernelResult Run(CertificateCase test) =>
        ProofKernel.Check(test.Goal, test.Assumptions, test.Certificate, test.Budget);

    public static async Task ExpectRowsAsync(
        (string Label, string[] Cases)[] rows,
        CancellationToken cancellationToken)
    {
        foreach ((string label, string[] cases) in rows)
        {
            try
            {
                await ExpectAsync(cancellationToken, cases).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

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
        (int waiting, bool rule) = WaitingStep(test);
        if (waiting > 0 && (test.Accepted || test.Step >= waiting))
        {
            Check.True(
                !result.IsAccepted && result.Step == waiting && (!rule || result.Reason.Contains("is not a rule of the kernel", StringComparison.Ordinal)),
                $"{test.Name}: waits for {(rule ? "a rule" : "a head")} not yet built, so it should be refused at step {waiting}{(rule ? " as an unknown rule" : string.Empty)}, but the kernel said {result.Verdict} at step {result.Step}: {result.Reason}");
            return;
        }

        string verdict = test.Accepted ? "accepted" : "refused";
        Check.True(
            result.IsAccepted == test.Accepted && result.Step == test.Step,
            $"{test.Name}: expected {verdict} at step {test.Step} but the kernel said {result.Verdict} at step {result.Step}: {result.Reason}");
    }

    public static bool Unbuilt(string word) =>
        HeadProbes.TryGetValue(word, out string? value)
            ? !ProofKernel.Check($"(= {Probe(word)} {value})", [], ProofKernel.Header + $"\n1 goal : (not (= {Probe(word)} {value}))\n2 eval {Probe(word)} : (= {Probe(word)} {value})\n3 contra #2 #1 : false\n").IsAccepted
            : ProofKernel.Check("p", [], ProofKernel.Header + "\n1 " + word + " : false\n").Reason.Contains($"'{word}' is not a rule of the kernel", StringComparison.Ordinal);

    public static (int Step, bool Rule) WaitingStep(CertificateCase test)
    {
        string[] unbuilt = [.. test.Pending.Where(Unbuilt)];
        if (unbuilt.Length == 0)
        {
            return (0, false);
        }

        string[] lines = test.Certificate.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            string[] words = lines[i].Split(' ');
            if (words.Length > 1 && unbuilt.Contains(words[1], StringComparer.Ordinal) && !HeadProbes.ContainsKey(words[1]))
            {
                return (i, true);
            }

            if (words.Length > 1 && words[1] is "eval" or "cases" && unbuilt.Any(h => HeadProbes.ContainsKey(h) && lines[i].Contains("(" + h + " ", StringComparison.Ordinal)))
            {
                return (i, false);
            }
        }

        Check.Fail($"{test.Name}: pending words {string.Join(' ', unbuilt)} are not used by any step");
        return (0, false);
    }

    private static readonly Dictionary<string, string> HeadProbes = new(StringComparer.Ordinal)
    {
        ["fadd"] = "0", ["fsub"] = "0", ["fmul"] = "0", ["fdiv"] = "0", ["frem"] = "0", ["ffrom"] = "0", ["fto"] = "0", ["fval"] = "0",
        ["tlen"] = "0", ["tat"] = "-1", ["tcat"] = "0", ["tsub"] = "0", ["tone"] = "1", ["tcmp"] = "0",
    };

    private static string Probe(string head) =>
        head switch
        {
            "fdiv" or "frem" => $"({head} 0 4607182418800017408)",
            "fadd" or "fsub" or "fmul" or "tat" or "tcat" or "tcmp" => $"({head} 0 0)",
            "tsub" => $"({head} 0 0 0)",
            _ => $"({head} 0)",
        };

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
        var pending = new List<string>();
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
                case "pending":
                    pending.AddRange(value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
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
        return new CertificateCase(name, goal!, assumptions, certificate, budget, verdict == "accepted", step!.Value, pending);
    }
}
