using System.Buffers.Binary;
using System.Text.Json;
using Agni.Cache;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.Tests.Bounded;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Cache;

internal static class CacheTests
{
    private const string Fee =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n";

    private const string Two = "fn two() -> Int\n    ensures result == 2\n{\n    return 1 + 1\n}\n";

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
    private static async Task Reuse_cases(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(Repo.Root, "artifacts", "cache-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var memory = new MemoryCertificateStore();
            (string Source, string? Imported, ICertificateStore First, ICertificateStore Second)[] rows =
            [
                (Fee, null, memory, memory),
                (Fee, null, new FolderCertificateStore(folder), new FolderCertificateStore(folder)),
                (Two, null, memory, memory),
                ("use other\n\n" + Fee, Two, new FolderCertificateStore(Path.Combine(folder, "multi")), new FolderCertificateStore(Path.Combine(folder, "multi"))),
            ];
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string entry = Path.Combine(folder, "cache.agni");
                if (row.Imported is not null)
                {
                    await File.WriteAllTextAsync(entry, row.Source, cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(folder, "other.agni"), row.Imported, cancellationToken).ConfigureAwait(false);
                }

                CoreProgram program = await LoadAsync().ConfigureAwait(false);
                var cold = new ObservedStore(row.First);
                var warm = new ObservedStore(row.Second);
                VerificationReport plain = Verifier.Verify(program, cancellationToken);
                VerificationReport first = Verifier.Verify(program, new VerifyOptions { CertificateStore = cold }, cancellationToken);
                VerificationReport second = Verifier.Verify(await LoadAsync().ConfigureAwait(false), new VerifyOptions { CertificateStore = warm }, cancellationToken);
                Check.True(first.Results.Count > 1 && first.Results.All(static r => r.Proved), "the fixture has multiple kernel proofs");
                Check.True(cold.Writes.ToHashSet().SetEquals(first.Results.Select(static r => KeyOf(r.Obligation))), "every proof was stored");
                Check.True(warm.Hits.ToHashSet().SetEquals(cold.Writes), "every stored proof was read");
                Check.Equal(cold.Writes.Count, warm.Hits.Count, "the warm run read one cached certificate per stored proof");
                Check.Equal(0, warm.Writes.Count, "a warm run makes no writes");
                Check.Equal(first.ProofWork, second.ProofWork, "the warm run charges each reused proof its recorded work, so budgets stop at the same place");
                Check.Equal(Json(plain), Json(first), "cold verification JSON");
                Check.Equal(Json(first), Json(second), "warm verification JSON");

                async Task<CoreProgram> LoadAsync()
                {
                    if (row.Imported is null)
                    {
                        return CoreKit.Lower(row.Source, "cache.agni");
                    }

                    CheckedProgram loaded = await ProgramLoader.LoadAsync(entry, cancellationToken).ConfigureAwait(false);
                    Check.Equal(2, loaded.Files.Count, "both source files were loaded");
                    Check.True(!loaded.HasErrors, "the two-file program checks");
                    return CoreLowering.Lower(loaded);
                }
            }
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Test]
    private static Task Must_refuse_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("flipped certificate byte", token => CheckHostileAsync(Damage.Flipped, warm: false, token)),
                ("truncated entry", token => CheckHostileAsync(Damage.Truncated, warm: false, token)),
                ("wrong checksum", token => CheckHostileAsync(Damage.Checksum, warm: false, token)),
                ("certificate from another goal", token => CheckHostileAsync(Damage.Swapped, warm: false, token)),
                ("older kernel key", token => CheckHostileAsync(Damage.Kernel, warm: false, token)),
                ("older format key", token => CheckHostileAsync(Damage.Format, warm: false, token)),
                ("over character limit within byte limit", token => CheckHostileAsync(Damage.Characters, warm: false, token)),
                ("over byte limit", token => CheckHostileAsync(Damage.Bytes, warm: false, token)),
            ],
            cancellationToken);

    [Test]
    private static Task Refused_entry_is_replaced_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("structurally invalid entry among warm entries", token => CheckHostileAsync(Damage.Truncated, warm: true, token)),
                ("kernel-refused entry among warm entries", token => CheckHostileAsync(Damage.Swapped, warm: true, token)),
                ("oversized entry among warm entries", token => CheckHostileAsync(Damage.Characters, warm: true, token)),
            ],
            cancellationToken);

    [Test]
    private static Task Concurrent_writers_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("two processes writing the same keys", token => CheckWritersAsync(sameKeys: true, token)),
                ("two processes writing disjoint keys", token => CheckWritersAsync(sameKeys: false, token)),
            ],
            cancellationToken);

    private static Task CheckHostileAsync(Damage damage, bool warm, CancellationToken cancellationToken)
    {
        string folder = NewFolder();
        try
        {
            var disk = new FolderCertificateStore(folder);
            CoreProgram program = CoreKit.Lower(Fee, "cache.agni");
            VerificationReport plain = Verifier.Verify(program, cancellationToken);
            var seeded = new MemoryCertificateStore();
            VerificationReport cold = Verifier.Verify(program, new VerifyOptions { CertificateStore = seeded }, cancellationToken);
            Check.Equal(Json(plain), Json(cold), "seeding gives the no-cache verdicts and proof JSON");
            Dictionary<CacheKey, ObligationResult> proofs = Proofs(plain);
            Check.True(proofs.Count > 1, "the fixture has distinct proved obligations");
            var target = proofs.First();
            if (warm)
            {
                foreach (var proof in proofs)
                {
                    disk.Write(proof.Key, seeded.Read(proof.Key)!);
                }
            }
            else
            {
                disk.Write(target.Key, seeded.Read(target.Key)!);
            }

            string path = EntryPath(folder, target.Key);
            byte[] original = File.ReadAllBytes(path);
            string? swapped = DamageEntry(damage, folder, target.Value, proofs.Values, seeded);
            Check.Equal(swapped, disk.Read(target.Key), "only an intact, wrong-goal certificate reaches the kernel");

            var observed = new ObservedStore(disk);
            VerificationReport repaired = Verifier.Verify(program, new VerifyOptions { CertificateStore = observed }, cancellationToken);
            Check.Equal(Json(plain), Json(repaired), "repaired verdicts and proof JSON equal the no-cache run");
            Check.Equal(plain.ProofWork, repaired.ProofWork, "repaired and reused proofs charge the cold work");
            Check.True(observed.Writes.ToHashSet().SetEquals(warm ? [target.Key] : proofs.Keys), "the verifier rewrites exactly the missing or refused proofs");
            Check.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(original), "the current entry was restored byte for byte");

            var after = new ObservedStore(disk);
            VerificationReport reused = Verifier.Verify(program, new VerifyOptions { CertificateStore = after }, cancellationToken);
            Check.Equal(Json(plain), Json(reused), "repaired cache is reusable with identical JSON");
            Check.True(after.Hits.ToHashSet().SetEquals(proofs.Keys), "all restored proofs were read");
            Check.Equal(0, after.Writes.Count, "reusing the restored entries requires no writes");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static string? DamageEntry(Damage damage, string folder, ObligationResult target, IEnumerable<ObligationResult> proofs,
        MemoryCertificateStore seeded)
    {
        CacheKey key = KeyOf(target.Obligation);
        string path = EntryPath(folder, key);
        switch (damage)
        {
            case Damage.Flipped:
            case Damage.Truncated:
            case Damage.Checksum:
                byte[] bytes = File.ReadAllBytes(path);
                if (damage == Damage.Truncated)
                {
                    File.WriteAllBytes(path, bytes.AsSpan(0, bytes.Length - 1));
                }
                else
                {
                    bytes[damage == Damage.Flipped ? bytes.Length - 1 : sizeof(int)] ^= 1;
                    File.WriteAllBytes(path, bytes);
                }

                break;
            case Damage.Swapped:
                ObligationResult other = proofs.First(proof => KeyOf(proof.Obligation) != key
                    && !Verifier.Judge(target.Obligation, proof.Certificate!, ProofKernel.DefaultStepBudget).Proved);
                var disk = new FolderCertificateStore(folder);
                CacheKey otherKey = KeyOf(other.Obligation);
                string otherPath = EntryPath(folder, otherKey);
                bool wasPresent = File.Exists(otherPath);
                string payload = seeded.Read(otherKey)!;
                disk.Write(otherKey, payload);
                File.Copy(otherPath, path, overwrite: true);
                if (!wasPresent)
                {
                    File.Delete(otherPath);
                }

                return payload;
            case Damage.Kernel:
            case Damage.Format:
                Obligation obligation = target.Obligation;
                CacheKey older = CacheKey.Of(obligation.Goal.Text, [.. obligation.Assumptions.Select(static a => a.Text)],
                    damage == Damage.Format ? 0 : 1, damage == Damage.Kernel ? "agni-certificate 0" : ProofKernel.Header);
                File.Move(path, EntryPath(folder, older));
                Check.Equal(seeded.Read(key), new FolderCertificateStore(folder).Read(older), "the intact entry exists under the historical key");
                break;
            case Damage.Characters:
            case Damage.Bytes:
                string oversized = new(damage == Damage.Characters ? 'x' : '界', ProofKernel.MaxCertificateChars + 1);
                string oversizedPayload = new CachedProof(oversized, 1).Encode();
                WriteRawEntry(path, oversizedPayload);
                if (damage == Damage.Characters)
                {
                    var memory = new MemoryCertificateStore();
                    memory.Write(key, seeded.Read(key)!);
                    memory.Write(key, oversizedPayload);
                    Check.Equal(seeded.Read(key), memory.Read(key), "an oversized write preserves a valid memory entry");
                    Check.True(!Verifier.Judge(target.Obligation, oversized, ProofKernel.DefaultStepBudget).Proved, "the kernel also refuses the oversized certificate");
                }

                break;
        }

        return null;
    }

    private static void WriteRawEntry(string path, string certificate)
    {
        CertificateEntry entry = CertificateEntry.Create(certificate);
        using FileStream file = File.Create(path);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, entry.Length);
        file.Write(length);
        file.Write(entry.Sha256);
        file.Write(entry.Text);
    }

    private static async Task CheckWritersAsync(bool sameKeys, CancellationToken cancellationToken)
    {
        string folder = NewFolder();
        try
        {
            string[] writers = ["fee", sameKeys ? "fee-peer" : "two"];
            var expected = new Dictionary<CacheKey, string>();
            string entries = Path.Combine(folder, "entries");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<ProcessResult>[] jobs = [.. writers.Select(writer => ProcessRun.RunAsync(ProcessRun.DotnetPath(),
                [typeof(CacheTests).Assembly.Location, "--cache-writer", folder, writer], folder, environment: null, stop.Token))];
            try
            {
                await WaitForWritersAsync(folder, writers, jobs, cancellationToken).ConfigureAwait(false);
                Check.True(!Directory.Exists(entries), "both processes are ready before any cache writes");
                File.WriteAllBytes(Path.Combine(folder, "start"), []);
                ProcessResult[] runs = await Task.WhenAll(jobs).ConfigureAwait(false);
                for (int i = 0; i < writers.Length; i++)
                {
                    Check.Equal(0, runs[i].ExitCode, runs[i].Error);
                    CoreProgram program = WriterProgram(writers[i]);
                    VerificationReport plain = Verifier.Verify(program, cancellationToken);
                    Check.Equal(Json(plain), runs[i].Output, "writer JSON equals the no-cache run");
                    Dictionary<CacheKey, ObligationResult> proofs = Proofs(plain);
                    if (i == 1)
                    {
                        Check.True(sameKeys ? expected.Keys.ToHashSet().SetEquals(proofs.Keys) : !expected.Keys.Any(proofs.ContainsKey),
                            "the fixtures have the intended key overlap");
                    }

                    var seeded = new MemoryCertificateStore();
                    Verifier.Verify(program, new VerifyOptions { CertificateStore = seeded }, cancellationToken);
                    foreach (CacheKey key in proofs.Keys)
                    {
                        expected[key] = seeded.Read(key)!;
                    }

                    var observed = new ObservedStore(new FolderCertificateStore(entries));
                    VerificationReport warm = Verifier.Verify(program, new VerifyOptions { CertificateStore = observed }, cancellationToken);
                    Check.Equal(Json(plain), Json(warm), "concurrent entries give identical verifier JSON");
                    Check.True(observed.Hits.ToHashSet().SetEquals(proofs.Keys), "the warm run reads every expected proof");
                    Check.Equal(0, observed.Writes.Count, "the warm run repairs no entries");
                }

                Check.True(expected.Keys.Select(key => EntryPath(entries, key)).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(Directory.GetFileSystemEntries(entries)), "only the expected whole entry files remain");
                var disk = new FolderCertificateStore(entries);
                foreach (var proof in expected)
                {
                    Check.Equal(proof.Value, disk.Read(proof.Key), "the file has a complete envelope and certificate");
                }
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(jobs).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task WaitForWritersAsync(string folder, string[] writers, Task<ProcessResult>[] jobs, CancellationToken cancellationToken)
    {
        while (writers.Any(writer => !File.Exists(Path.Combine(folder, writer + ".ready"))))
        {
            foreach (Task<ProcessResult> job in jobs.Where(static job => job.IsCompleted))
            {
                ProcessResult run = await job.ConfigureAwait(false);
                throw new CheckFailedException("A cache writer exited before the start signal. " + run.Error);
            }

            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task RunWriterAsync(string folder, string writer, CancellationToken cancellationToken)
    {
        var memory = new MemoryCertificateStore();
        var staged = new ObservedStore(memory);
        VerificationReport report = Verifier.Verify(WriterProgram(writer), new VerifyOptions { CertificateStore = staged }, cancellationToken);
        Check.True(staged.Writes.Count > 0, "the writer has fresh certificates to publish");
        File.WriteAllBytes(Path.Combine(folder, writer + ".ready"), []);
        while (!File.Exists(Path.Combine(folder, "start")))
        {
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        var disk = new FolderCertificateStore(Path.Combine(folder, "entries"));
        foreach (CacheKey key in staged.Writes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            disk.Write(key, memory.Read(key)!);
        }

        Console.Write(Json(report));
    }

    private static CoreProgram WriterProgram(string writer) => CoreKit.Lower(writer == "two" ? Two : Fee, "cache.agni");

    private static Dictionary<CacheKey, ObligationResult> Proofs(VerificationReport report) =>
        report.Results.Where(static result => result.Proved).DistinctBy(static result => KeyOf(result.Obligation))
            .ToDictionary(static result => KeyOf(result.Obligation));

    private static string NewFolder() =>
        Directory.CreateDirectory(Path.Combine(Repo.Root, "artifacts", "cache-tests", Guid.NewGuid().ToString("N"))).FullName;

    private static string EntryPath(string folder, CacheKey key) => Path.Combine(folder, key.Hex + ".cert");

    private enum Damage
    {
        Flipped,
        Truncated,
        Checksum,
        Swapped,
        Kernel,
        Format,
        Characters,
        Bytes,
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
        var memory = new MemoryCertificateStore();
        ObligationResult proved = Verifier.Prove(obligation, ProofKernel.DefaultStepBudget, memory);
        Check.True(proved.Proved, "the original certificate was accepted");
        Obligation other = obligation with { Goal = Formula.False };
        memory.Write(KeyOf(other), memory.Read(KeyOf(obligation))!);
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

    internal static CacheKey KeyOf(Obligation obligation) =>
        CacheKey.Of(obligation.Goal.Text, [.. obligation.Assumptions.Select(static a => a.Text)]);

    internal static string Json(VerificationReport report) => JsonSerializer.Serialize(new
    {
        Promises = report.Promises.Select(static p => new { p.Function, p.Promise.Text, p.Proved, p.Reason, p.Bound }),
        Arithmetic = report.Overflows.Select(static o => new { o.Function, o.Operation.Operation, o.Proved, o.Reason, o.Bound }),
        Proofs = report.Results.Select(static r => new { r.Obligation.Function, r.Obligation.Kind, r.Proved, r.Reason, r.Certificate }),
    });

    internal sealed class ObservedStore(ICertificateStore inner) : ICertificateStore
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
