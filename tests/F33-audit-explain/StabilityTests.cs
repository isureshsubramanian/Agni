using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
using Agni.TestRunner;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;

namespace Agni.Tests.AuditExplain;

internal static class StabilityTests
{
    private const string StableSample =
        "fn clamp_positive(x: Int, cap: Int) -> Int\n"
        + "    requires cap >= 0 and cap <= 1_000_000\n"
        + "    ensures result >= 0 and result <= cap\n"
        + "{\n"
        + "    if x < 0 {\n"
        + "        return 0\n"
        + "    }\n"
        + "    if x > cap {\n"
        + "        return cap\n"
        + "    }\n"
        + "    assert x >= 0 and x <= cap\n"
        + "    return x\n"
        + "}\n\n"
        + "fn count_up(limit: Int) -> Int\n"
        + "    requires limit >= 0 and limit <= 1_000\n"
        + "    ensures result == limit\n"
        + "{\n"
        + "    var i = 0\n"
        + "    while i < limit\n"
        + "        invariant 0 <= i and i <= limit\n"
        + "        decreases limit - i\n"
        + "    {\n"
        + "        i += 1\n"
        + "    }\n"
        + "    return i\n"
        + "}\n\n"
        + "fn main() {\n"
        + "    print(\"{clamp_positive(12, 10)} {count_up(4)}\")\n"
        + "}\n";

    [Test]
    private static Task Stability_stable_sample_and_determinism(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("stable sample gives no finding", Stable_sample_gives_no_finding),
                ("the same seeds give the same report", Same_seeds_give_the_same_report),
                ("each seed confirms an overflow in main", static async rowToken =>
                {
                    CoreProgram program = CoreKit.Lower("""
                        fn main() {
                            let a = 3037000500
                            print("{a * a}")
                        }
                        """, "overflow.agni");
                    StabilityReport report = await StabilityVerifier.CheckAsync(program, rowToken).ConfigureAwait(false);
                    StabilityItem item = report.Items.Single();
                    Check.Equal("main", item.Function);
                    Check.Equal("arithmetic", item.Kind);
                    Check.Equal(report.Seeds.Count, item.Verdicts.Count);
                    foreach (SeedVerdict verdict in item.Verdicts)
                    {
                        Check.Equal("Broken", verdict.Verdict, $"seed {verdict.Seed}");
                    }
                }),
            ],
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Fragile_sample_is_reported(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proof found in one assumption order only", Proof_found_in_one_assumption_order_only_is_reported),
                ("proof sensitive to per-file obligation budget order", Proof_sensitive_to_file_budget_order_is_reported),
            ],
            cancellationToken);

    private static async Task Stable_sample_gives_no_finding(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(StableSample, "stable.agni");
        VerificationReport plain = Verifier.Verify(program, cancellationToken);
        VerificationReport seedZero = Verifier.Verify(program, 0, cancellationToken);
        CheckSameVerification(plain, seedZero);

        foreach (int seed in ProofOrder.DefaultSeeds)
        {
            VerificationReport seeded = Verifier.Verify(program, seed, cancellationToken);
            foreach (ObligationResult proved in seeded.Results.Where(static r => r.Proved))
            {
                KernelResult checkedCertificate = ProofKernel.Check(
                    proved.Obligation.Goal.Text,
                    [.. proved.Obligation.Assumptions.Select(static a => a.Text)],
                    proved.Certificate!);
                Check.True(checkedCertificate.IsAccepted, $"seed {seed} certificate accepted by kernel: {checkedCertificate.Reason}");
            }
        }

        using CliKit kit = CliKit.Open("f33-stable");
        string path = await kit.WriteAsync("stable.agni", StableSample, cancellationToken).ConfigureAwait(false);

        (int helpCode, string helpOut, _) = await RunCliAsync(cancellationToken, "audit", "--help").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, helpCode, "audit help exit code");
        Check.Contains("--stability", helpOut);

        (int textCode, string textOut, string textErr) = await RunCliAsync(cancellationToken, "audit", path, "--stability").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, textCode, "stable text exit code: " + textErr);
        Check.Equal(string.Empty, textErr, "stable text error output");
        Check.Contains("Stability (seeds 0, 1, 2, 3): 0 of 6 promises fragile; 0 of 2 checks fragile.", textOut);
        Check.DoesNotContain("  fragile  ", textOut);

        (int jsonCode, string jsonOut, string jsonErr) = await RunCliAsync(cancellationToken, "audit", path, "--stability", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, jsonCode, "stable json exit code");
        Check.Equal(string.Empty, jsonErr, "stable json error output");
        using JsonDocument doc = JsonDocument.Parse(jsonOut);
        JsonElement root = doc.RootElement;
        Check.Equal("audit", root.GetProperty("command").GetString(), "command");
        Check.True(root.GetProperty("ok").GetBoolean(), "ok");
        JsonElement stability = root.GetProperty("stability");
        Check.True(stability.GetProperty("stable").GetBoolean(), "stable flag");
        Check.SameItems([0, 1, 2, 3], stability.GetProperty("seeds").EnumerateArray().Select(static e => e.GetInt32()).ToList(), "seeds");
        Check.Equal(6, stability.GetProperty("promises").GetInt32(), "promises count");
        Check.Equal(0, stability.GetProperty("fragilePromises").GetInt32(), "fragile promises count");
        Check.Equal(2, stability.GetProperty("checks").GetInt32(), "checks count");
        Check.Equal(0, stability.GetProperty("fragileChecks").GetInt32(), "fragile checks count");
        Check.Equal(0, stability.GetProperty("fragileCount").GetInt32(), "fragile count");
        Check.Equal(0, stability.GetProperty("fragile").GetArrayLength(), "fragile list empty");
    }

    private static async Task Same_seeds_give_the_same_report(CancellationToken cancellationToken)
    {
        string fragileSource = BuildAssumptionOrderFragileSample();
        using CliKit kit = CliKit.Open("f33-repeat");
        string stablePath = await kit.WriteAsync("stable.agni", StableSample, cancellationToken).ConfigureAwait(false);
        string fragilePath = await kit.WriteAsync("fragile.agni", fragileSource, cancellationToken).ConfigureAwait(false);

        (int stableCodeA, string stableTextA, _) = await RunCliAsync(cancellationToken, "audit", stablePath, "--stability").ConfigureAwait(false);
        (int stableCodeB, string stableTextB, _) = await RunCliAsync(cancellationToken, "audit", stablePath, "--stability").ConfigureAwait(false);
        Check.Equal(stableCodeA, stableCodeB, "stable exit code repeated");
        Check.Equal(stableTextA, stableTextB, "stable text report repeated");

        (int fragileCodeA, string fragileTextA, _) = await RunCliAsync(cancellationToken, "audit", fragilePath, "--stability").ConfigureAwait(false);
        (int fragileCodeB, string fragileTextB, _) = await RunCliAsync(cancellationToken, "audit", fragilePath, "--stability").ConfigureAwait(false);
        Check.Equal(fragileCodeA, fragileCodeB, "fragile exit code repeated");
        Check.Equal(fragileTextA, fragileTextB, "fragile text report repeated");

        ProcessResult jsonA = await kit.AgniAsync(cancellationToken, "audit", fragilePath, "--stability", "--json").ConfigureAwait(false);
        ProcessResult jsonB = await kit.AgniAsync(cancellationToken, "audit", fragilePath, "--stability", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, jsonA.ExitCode, "fragile json exit code");
        Check.Equal(jsonA.ExitCode, jsonB.ExitCode, "fragile json exit code repeated in a separate process");
        Check.Equal(jsonA.Output, jsonB.Output, "fragile json report repeated in a separate process");

        CoreProgram fragileProgram = CoreKit.Lower(fragileSource, "fragile.agni");
        foreach (int seed in new[] { 0, 1, 2, 3, 17 })
        {
            VerificationReport first = Verifier.Verify(fragileProgram, seed, cancellationToken);
            VerificationReport second = Verifier.Verify(fragileProgram, seed, cancellationToken);
            CheckSameVerification(first, second);
        }
    }

    private static async Task Proof_found_in_one_assumption_order_only_is_reported(CancellationToken cancellationToken)
    {
        string source = BuildAssumptionOrderFragileSample();
        CoreProgram program = CoreKit.Lower(source, "fragile_assumptions.agni");
        Obligation obligation = ObligationGenerator.Generate(program).Obligations.Single(static o => o.Kind == ObligationKind.Ensures);

        ProofAttempt defaultAttempt = AutoProver.Prove(obligation.Goal, obligation.Assumptions);
        ProofAttempt seedZeroAttempt = AutoProver.Prove(obligation.Goal, obligation.Assumptions, 0);
        Check.True(defaultAttempt.Found, "default AutoProver.Prove finds the proof");
        Check.Equal(defaultAttempt.Certificate, seedZeroAttempt.Certificate, "seed 0 matches default AutoProver.Prove certificate");
        Check.Equal(defaultAttempt.Work, seedZeroAttempt.Work, "seed 0 matches default AutoProver.Prove work");

        int provedExtra = 0;
        foreach (int extraSeed in ProofOrder.ExtraSeeds)
        {
            if (AutoProver.Prove(obligation.Goal, obligation.Assumptions, extraSeed).Found)
            {
                provedExtra++;
            }
        }

        Check.Equal(0, provedExtra, "extra seeds do not find the proof within budget");

        using CliKit kit = CliKit.Open("f33-fragile-assumptions");
        string path = await kit.WriteAsync("fragile_assumptions.agni", source, cancellationToken).ConfigureAwait(false);

        (int textCode, string textOut, string textErr) = await RunCliAsync(cancellationToken, "audit", path, "--stability").ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, textCode, "fragile sample makes audit --stability exit 1");
        Check.Equal(string.Empty, textErr, "no check diagnostics");
        Check.Contains("Stability (seeds 0, 1, 2, 3): 1 of 27 promises fragile; 0 of 0 checks fragile.", textOut);
        Check.Contains("  fragile  fragile_order  ensures result (Proved in 1 of 4 orders)", textOut);
        Check.Contains("seed 0: Proved, seed 1: not sure, seed 2: not sure, seed 3: not sure", textOut);

        (int jsonCode, string jsonOut, _) = await RunCliAsync(cancellationToken, "audit", path, "--stability", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, jsonCode, "fragile json exit code");
        using JsonDocument doc = JsonDocument.Parse(jsonOut);
        JsonElement root = doc.RootElement;
        Check.True(!root.GetProperty("ok").GetBoolean(), "ok is false when fragile");
        Check.Equal("fragile", root.GetProperty("status").GetString(), "status is fragile");
        JsonElement stability = root.GetProperty("stability");
        Check.True(!stability.GetProperty("stable").GetBoolean(), "stable is false");
        Check.Equal(1, stability.GetProperty("fragilePromises").GetInt32(), "fragilePromises");
        Check.Equal(0, stability.GetProperty("fragileChecks").GetInt32(), "fragileChecks");
        Check.Equal(1, stability.GetProperty("fragileCount").GetInt32(), "fragileCount");
        JsonElement item = stability.GetProperty("fragile").EnumerateArray().Single();
        Check.Equal("fragile_order", item.GetProperty("function").GetString(), "function");
        Check.Equal("fragile_order", item.GetProperty("id").GetString(), "id");
        Check.Equal("ensures", item.GetProperty("kind").GetString(), "kind");
        Check.Equal("ensures result", item.GetProperty("text").GetString(), "text");
        Check.Equal(1, item.GetProperty("provedOrders").GetInt32(), "provedOrders");
        Check.Equal(4, item.GetProperty("totalOrders").GetInt32(), "totalOrders");
        string[] seedVerdicts = [.. item.GetProperty("verdicts").EnumerateArray().Select(static v => v.GetProperty("verdict").GetString()!)];
        Check.Equal("Proved", seedVerdicts[0], "seed 0 verdict");
        Check.Equal("not sure", seedVerdicts[1], "seed 1 verdict");
        Check.Equal("not sure", seedVerdicts[2], "seed 2 verdict");
        Check.Equal("not sure", seedVerdicts[3], "seed 3 verdict");
    }

    private static Task Proof_sensitive_to_file_budget_order_is_reported(CancellationToken cancellationToken)
    {
        const string Source = """
            fn tail_goal(x: Int) -> Int
                requires x >= 0 and x <= 1_000
                ensures result > x
            {
                return x + 1
            }
            """;
        CoreProgram program = CoreKit.Lower(Source, "fragile_budget.agni");
        ObligationSet generated = ObligationGenerator.Generate(program);
        Obligation arithmetic = generated.Obligations.Single(static o => o.Kind == ObligationKind.Overflow);
        Obligation promise = generated.Obligations.Single(static o => o.Kind == ObligationKind.Ensures);
        ObligationSet pair = generated with { Obligations = [arithmetic, promise] };
        var runs = ProofOrder.DefaultSeeds.Select(seed => (
            Seed: seed,
            Report: Verifier.ProveAll(program, pair, AutoProver.DefaultStepBudget, seed, cancellationToken, fileWorkBudget: 1))).ToList();

        VerificationReport seedZero = runs[0].Report;
        Check.True(seedZero.Results[0].Proved, "seed 0 proves the arithmetic check before the budget runs out");
        Check.Equal(Verifier.FileBudgetUsed, seedZero.Results[1].Reason, "seed 0 reaches the promise after the budget runs out");
        foreach ((_, VerificationReport report) in runs.Skip(1))
        {
            Check.Equal(Verifier.FileBudgetUsed, report.Results[0].Reason, "extra seeds reach the arithmetic check after the budget runs out");
            Check.True(report.Results[1].Proved, "extra seeds prove the promise first and keep the result in source order");
        }

        StabilityReport stability = StabilityVerifier.Compare(program, runs);
        Check.Equal(1, stability.FragilePromiseCount, "one promise is fragile under the file work budget");
        Check.Equal(1, stability.FragileCheckCount, "one arithmetic check is fragile under the file work budget");
        Check.Contains("'+' at ", stability.Fragile.Single(static item => !item.IsPromise).Text);
        return Task.CompletedTask;
    }

    private static string BuildAssumptionOrderFragileSample()
    {
        const int Distractors = 24;
        var builder = new StringBuilder();
        builder.Append("fn fragile_order(x: Bool, p: Bool, q: Bool");
        for (int i = 0; i < Distractors; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $", a{i}: Bool, b{i}: Bool");
        }

        builder.Append(") -> Bool\n");
        builder.Append("    requires (p and q) or (not p and not q) or x\n");
        builder.Append("    requires (p and not q) or (not p and q) or x\n");
        for (int i = 0; i < Distractors; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"    requires a{i} or b{i} or x\n");
        }

        builder.Append("    ensures result\n{\n    return x\n}\n");
        return builder.ToString();
    }

    private static async Task<(int Code, string Out, string Err)> RunCliAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    private static void CheckSameVerification(VerificationReport expected, VerificationReport actual)
    {
        Check.Equal(expected.Results.Count, actual.Results.Count, "obligation result count");
        for (int i = 0; i < expected.Results.Count; i++)
        {
            Check.Equal(expected.Results[i].Proved, actual.Results[i].Proved, $"result {i} proved");
            Check.Equal(expected.Results[i].Reason, actual.Results[i].Reason, $"result {i} reason");
            Check.Equal(expected.Results[i].Certificate, actual.Results[i].Certificate, $"result {i} certificate");
        }

        Check.Equal(expected.Promises.Count, actual.Promises.Count, "promise verdict count");
        for (int i = 0; i < expected.Promises.Count; i++)
        {
            Check.Equal(expected.Promises[i].Proved, actual.Promises[i].Proved, $"promise {i} proved");
            Check.Equal(expected.Promises[i].Reason, actual.Promises[i].Reason, $"promise {i} reason");
        }

        Check.Equal(expected.Overflows.Count, actual.Overflows.Count, "overflow verdict count");
        for (int i = 0; i < expected.Overflows.Count; i++)
        {
            Check.Equal(expected.Overflows[i].Proved, actual.Overflows[i].Proved, $"overflow {i} proved");
            Check.Equal(expected.Overflows[i].Reason, actual.Overflows[i].Reason, $"overflow {i} reason");
        }
    }
}
