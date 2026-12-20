using System.Text.Json;
using Agni.Cache;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Bounded;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Cache;

internal static class CacheTests
{
    private const string Fee =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n";

    [Test]
    private static Task Key_cases(CancellationToken cancellationToken)
    {
        CacheKey baseline = CacheKey.Of("goal", ["ab", "c"]);
        (string Label, CacheKey Key, bool Same)[] rows =
        [
            ("same inputs", CacheKey.Of("goal", ["ab", "c"]), true),
            ("different goal", CacheKey.Of("other", ["ab", "c"]), false),
            ("different assumption boundaries", CacheKey.Of("goal", ["a", "bc"]), false),
            ("different assumption order", CacheKey.Of("goal", ["c", "ab"]), false),
            ("different kernel version", CacheKey.Of("goal", ["ab", "c"], 1, "another kernel version"), false),
            ("different format version", CacheKey.Of("goal", ["ab", "c"], 2, ProofKernel.Header), false),
        ];
        Check.Equal(32, Convert.FromHexString(baseline.Hex).Length, "SHA-256 byte length");
        Check.Equal(baseline, CacheKey.Of("goal", ["ab", "c"], 1, ProofKernel.Header), "production versions");
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(row.Same, baseline == row.Key, row.Label);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Reuse_cases(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(Repo.Root, "artifacts", "cache-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var memory = new MemoryCertificateStore();
            (string Source, ICertificateStore First, ICertificateStore Second)[] rows =
            [
                (Fee, memory, memory),
                (Fee, new FolderCertificateStore(folder), new FolderCertificateStore(folder)),
                ("fn two() -> Int\n    ensures result == 2\n{\n    return 1 + 1\n}\n", memory, memory),
            ];
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CoreProgram program = CoreKit.Lower(row.Source, "cache.agni");
                var cold = new ObservedStore(row.First);
                var warm = new ObservedStore(row.Second);
                VerificationReport plain = Verifier.Verify(program, cancellationToken);
                VerificationReport first = Verifier.Verify(program, new VerifyOptions { CertificateStore = cold }, cancellationToken);
                VerificationReport second = Verifier.Verify(program, new VerifyOptions { CertificateStore = warm }, cancellationToken);
                Check.True(first.Results.Count > 1 && first.Results.All(static r => r.Proved), "the fixture has multiple kernel proofs");
                Check.True(cold.Writes.ToHashSet().SetEquals(first.Results.Select(static r => KeyOf(r.Obligation))), "every proof was stored");
                Check.True(warm.Hits.ToHashSet().SetEquals(cold.Writes), "every stored proof was read");
                Check.Equal(0, warm.Writes.Count, "a warm run makes no writes");
                Check.True(second.ProofWork < first.ProofWork, "the warm run saves proof work");
                Check.Equal(Json(plain), Json(first), "cold verification JSON");
                Check.Equal(Json(first), Json(second), "warm verification JSON");
            }
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Never_stored_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("refused and not sure", RefusedAsync),
                ("Broken and budget exhausted", BrokenAndBudgetAsync),
                ("Bounded", BoundedAsync),
            ],
            cancellationToken);

    private static Task RefusedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var obligation = new Obligation("cache", ObligationKind.Ensures, null, null, default, Formula.True, [], null);
        ObligationResult proved = Verifier.Prove(obligation, ProofKernel.DefaultStepBudget);
        Check.True(proved.Proved, "the original certificate was accepted");
        Obligation other = obligation with { Goal = Formula.False };
        var memory = new MemoryCertificateStore();
        memory.Write(KeyOf(other), proved.Certificate!);
        var store = new ObservedStore(memory);
        Check.True(!Verifier.Judge(other, proved.Certificate!, ProofKernel.DefaultStepBudget).Proved, "the swapped certificate is refused");
        ObligationResult result = Verifier.Prove(other, ProofKernel.DefaultStepBudget, store);
        Check.Equal(1, store.Hits.Count, "the swapped certificate reached the verifier");
        Check.Equal(Verifier.Prove(other, ProofKernel.DefaultStepBudget), result, "the not-sure result comes from fresh proof");
        Check.True(!result.Proved && result.Certificate is null, "the false goal remains not sure");
        Check.Equal(0, store.Writes.Count, "no refused or not-sure entry was written");
        return Task.CompletedTask;
    }

    private static async Task BrokenAndBudgetAsync(CancellationToken cancellationToken)
    {
        const string Broken = "fn wrong() -> Int\n    ensures result == 2\n{\n    return 1\n}\n";
        CoreProgram broken = CoreKit.Lower(Broken, "broken.agni");
        var store = new ObservedStore(new MemoryCertificateStore());
        var options = new VerifyOptions { CertificateStore = store };
        VerificationReport report = Verifier.Verify(broken, options, cancellationToken);
        report = await Counterexamples.ReplayAsync(broken, report, runMain: true, cancellationToken).ConfigureAwait(false);
        Check.True(report.Promises.Any(static p => p.IsBroken), "replay establishes a Broken promise");
        Check.Equal(0, store.Writes.Count, "the Broken obligation was not written");

        CoreProgram fee = CoreKit.Lower(Fee, "cache.agni");
        VerificationReport exhausted = Verifier.Verify(fee, options with { FileWorkBudget = 0 }, cancellationToken);
        Check.True(exhausted.Results.Any(static r => r.Reason == Verifier.FileBudgetUsed), "the file proof budget stopped attempts");
        Check.Equal(0, store.Writes.Count, "budget exhaustion writes no entry");
    }

    private static async Task BoundedAsync(CancellationToken cancellationToken)
    {
        string source = await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false);
        var store = new ObservedStore(new MemoryCertificateStore());
        CoreProgram program = CoreKit.Lower(source, BoundedKit.FileName);
        VerificationReport plain = Verifier.Verify(program, new VerifyOptions { CertificateStore = store }, cancellationToken);
        int writes = store.Writes.Count;
        BoundedRun bounded = BoundedVerifier.Verify(program, 8, cancellationToken);
        VerificationReport merged = BoundedVerifier.Merge(program, plain, bounded);
        BoundedKit.IsBounded(merged, "count_down", "ensures result == 0", 8);
        Check.Equal(writes, store.Writes.Count, "the bounded pass writes no entries");
        HashSet<CacheKey> plainProofs = plain.Results.Where(static r => r.Proved).Select(static r => KeyOf(r.Obligation)).ToHashSet();
        CacheKey[] boundedOnly = [.. bounded.Report.Results
            .Where(static r => r.Proved && r.Obligation.Function == "count_down" && r.Obligation.Kind == ObligationKind.Ensures)
            .Select(static r => KeyOf(r.Obligation)).Where(key => !plainProofs.Contains(key))];
        Check.True(boundedOnly.Length > 0, "the Bounded promise has certificates specific to the bounded pass");
        Check.True(boundedOnly.All(key => store.Read(key) is null), "bounded-only certificates are absent from the store");
    }

    private static CacheKey KeyOf(Obligation obligation) =>
        CacheKey.Of(obligation.Goal.Text, [.. obligation.Assumptions.Select(static a => a.Text)]);

    private static string Json(VerificationReport report) => JsonSerializer.Serialize(new
    {
        Promises = report.Promises.Select(static p => new { p.Function, p.Promise.Text, p.Proved, p.Reason, p.Bound }),
        Arithmetic = report.Overflows.Select(static o => new { o.Function, o.Operation.Operation, o.Proved, o.Reason, o.Bound }),
        Proofs = report.Results.Select(static r => new { r.Obligation.Function, r.Obligation.Kind, r.Proved, r.Reason, r.Certificate }),
    });

    private sealed class ObservedStore(ICertificateStore inner) : ICertificateStore
    {
        public List<CacheKey> Hits { get; } = [];

        public List<CacheKey> Writes { get; } = [];

        public string? Read(CacheKey key)
        {
            string? certificate = inner.Read(key);
            if (certificate is not null)
            {
                Hits.Add(key);
            }

            return certificate;
        }

        public void Write(CacheKey key, string certificate)
        {
            inner.Write(key, certificate);
            Writes.Add(key);
        }
    }
}
