using Agni.Cache;
using Agni.Cli;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Cache;

internal static class CacheCommandTests
{
    private const string Fee =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n";

    private const string Two = "fn two() -> Int\n    ensures result == 2\n{\n    return 1 + 1\n}\n";

    private const string Program = Fee + "\n" + Two + "\nfn main() {\n    print(\"{add_fee(5)} {two()}\")\n}\n";

    private static readonly Dictionary<string, string?> NoBuildServer = new(StringComparer.Ordinal) { ["CI"] = null };

    private static readonly Dictionary<string, string?> BuildServer = new(StringComparer.Ordinal) { ["CI"] = "true" };

    [Test]
    private static Task Edit_cases(CancellationToken cancellationToken)
    {
        (string Label, string After)[] rows =
        [
            ("a changed body", Program.Replace("return amount + 25", "return 25 + amount", StringComparison.Ordinal)),
            ("a changed ensures", Program.Replace("ensures result > amount", "ensures result >= amount + 25", StringComparison.Ordinal)),
            ("a changed requires", Program.Replace("amount <= 1_000_000", "amount <= 500_000", StringComparison.Ordinal)),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.True(!string.Equals(Program, row.After, StringComparison.Ordinal), row.Label + ": the edit applies");
            var memory = new MemoryCertificateStore();
            var cold = new CacheTests.ObservedStore(memory);
            Verifier.Verify(CoreKit.Lower(Program, "edit.agni"), new VerifyOptions { CertificateStore = cold }, cancellationToken);
            CoreProgram after = CoreKit.Lower(row.After, "edit.agni");
            var warm = new CacheTests.ObservedStore(memory);
            VerificationReport reused = Verifier.Verify(after, new VerifyOptions { CertificateStore = warm }, cancellationToken);
            VerificationReport plain = Verifier.Verify(after, cancellationToken);
            HashSet<CacheKey> proved = [.. reused.Results.Where(static r => r.Proved).Select(static r => CacheTests.KeyOf(r.Obligation))];
            HashSet<CacheKey> before = [.. cold.Writes];
            Check.True(reused.Results.All(static r => r.Proved), row.Label + ": everything is proved after the edit");
            Check.Equal(CacheTests.Json(plain), CacheTests.Json(reused), row.Label + ": the same answers as without a cache");
            Check.Equal(plain.ProofWork, reused.ProofWork, row.Label + ": the same work is charged");
            Check.True(warm.Hits.ToHashSet().SetEquals(proved.Intersect(before)), row.Label + ": every unchanged goal is read from the cache");
            Check.True(warm.Writes.ToHashSet().SetEquals(proved.Except(before)), row.Label + ": only the changed goals are proved and stored again");
            Check.True(warm.Hits.Count > 0 && warm.Writes.Count > 0, row.Label + ": the edit leaves some goals and changes others");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Place_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("in the folder of agni.toml", ProjectPlaceAsync),
                ("beside the file without a project", FilePlaceAsync),
                ("size limit removes the least recently used", SizeLimitAsync),
                ("clearing and an unusable folder", ClearingAsync),
            ],
            cancellationToken);

    [Test]
    private static Task Mode_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("off for --no-cache, release and build servers", OffModesAsync),
                ("build answers never depend on the cache", BuildAnswersAsync),
                ("check and build give the same answers with and without the cache", CommandAnswersAsync),
            ],
            cancellationToken);

    private static async Task ProjectPlaceAsync(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("cache-project");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "agni.toml"), "name = \"shop\"\nversion = \"0.1.0\"\n", cancellationToken).ConfigureAwait(false);
            string source = Path.Combine(root, "src", "fee.agni");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, Program, cancellationToken).ConfigureAwait(false);
            Check.Equal(Path.Combine(root, ".agni", "cache"), ProofCache.FolderFor(source), "the cache sits in the project folder");
            ProcessResult run = await AgniAsync(root, NoBuildServer, cancellationToken, "verify", Path.Combine("src", "fee.agni")).ConfigureAwait(false);
            Check.Equal(0, run.ExitCode, "verify succeeds: " + run.Error);
            Check.True(Entries(Path.Combine(root, ".agni", "cache")) > 0, "verify stored proofs in the project cache");
            Check.True(!Directory.Exists(Path.Combine(root, "src", ".agni")), "nothing is stored beside the file of a project");
        }
        finally
        {
            Remove(root);
        }
    }

    private static async Task FilePlaceAsync(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("cache-file");
        try
        {
            string source = Path.Combine(root, "fee.agni");
            await File.WriteAllTextAsync(source, Program, cancellationToken).ConfigureAwait(false);
            Check.Equal(Path.Combine(root, ".agni", "cache"), ProofCache.FolderFor(source), "the cache sits beside the file");
            ProcessResult run = await AgniAsync(root, NoBuildServer, cancellationToken, "check", "fee.agni").ConfigureAwait(false);
            Check.Equal(0, run.ExitCode, "check succeeds: " + run.Error);
            Check.True(Entries(Path.Combine(root, ".agni", "cache")) > 0, "check stored proofs beside the file");
        }
        finally
        {
            Remove(root);
        }
    }

    private static Task SizeLimitAsync(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("cache-size");
        try
        {
            Check.Equal(256L * 1024 * 1024, FolderCertificateStore.DefaultMaxBytes, "the cache keeps at most 256 MB");
            var store = new FolderCertificateStore(root);
            CacheKey[] keys = [CacheKey.Of("a", []), CacheKey.Of("b", []), CacheKey.Of("c", [])];
            DateTime start = DateTime.UtcNow.AddHours(-3);
            for (int i = 0; i < keys.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                store.Write(keys[i], new string('x', 1000));
                File.SetLastWriteTimeUtc(Path.Combine(root, keys[i].Hex + ".cert"), start.AddMinutes(i));
            }

            string staleTemp = Path.Combine(root, "stale.tmp");
            string freshTemp = Path.Combine(root, "fresh.tmp");
            File.WriteAllText(staleTemp, "partial");
            File.WriteAllText(freshTemp, "partial");
            File.SetLastWriteTimeUtc(staleTemp, start);
            long entry = new FileInfo(Path.Combine(root, keys[0].Hex + ".cert")).Length;
            store.Trim(FolderCertificateStore.DefaultMaxBytes);
            Check.True(keys.All(k => store.Read(k) is not null), "under the limit nothing is removed");
            foreach ((CacheKey key, int minute) in keys.Select(static (k, i) => (k, i)))
            {
                File.SetLastWriteTimeUtc(Path.Combine(root, key.Hex + ".cert"), start.AddMinutes(minute));
            }

            Check.True(store.Read(keys[0]) is not null, "reading the oldest entry marks it as used");
            store.Trim(2 * entry);
            Check.True(store.Read(keys[0]) is not null, "the entry used last stays");
            Check.True(store.Read(keys[1]) is null, "the least recently used entry is removed first");
            Check.True(store.Read(keys[2]) is not null, "the newer entry stays");
            Check.True(!File.Exists(staleTemp) && File.Exists(freshTemp), "a stale partial write is removed, a fresh one is left to its writer");
            store.Trim(0);
            Check.Equal(0, Entries(root), "a limit of zero removes every entry");
        }
        finally
        {
            Remove(root);
        }

        return Task.CompletedTask;
    }

    private static Task ClearingAsync(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("cache-clear");
        try
        {
            CoreProgram program = CoreKit.Lower(Program, "clear.agni");
            string folder = Path.Combine(root, ".agni", "cache");
            string plain = CacheTests.Json(Verifier.Verify(program, cancellationToken));
            string first = CacheTests.Json(Verifier.Verify(program, new VerifyOptions { CertificateStore = new FolderCertificateStore(folder) }, cancellationToken));
            int stored = Entries(folder);
            Check.True(stored > 0, "the first run stored its proofs");
            Directory.Delete(Path.Combine(root, ".agni"), recursive: true);
            string again = CacheTests.Json(Verifier.Verify(program, new VerifyOptions { CertificateStore = new FolderCertificateStore(folder) }, cancellationToken));
            Check.Equal(stored, Entries(folder), "after clearing, the next run proves and stores everything again");
            string blocked = Path.Combine(root, "blocked");
            File.WriteAllText(blocked, "a file where the cache folder should be");
            string unusable = CacheTests.Json(Verifier.Verify(program, new VerifyOptions { CertificateStore = new FolderCertificateStore(Path.Combine(blocked, "cache")) }, cancellationToken));
            new FolderCertificateStore(Path.Combine(blocked, "cache")).Trim(0);
            Check.Equal(plain, first, "a cold cache gives the answers of no cache");
            Check.Equal(plain, again, "a cleared cache gives the answers of no cache");
            Check.Equal(plain, unusable, "an unusable cache folder is silent and gives the answers of no cache");
        }
        finally
        {
            Remove(root);
        }

        return Task.CompletedTask;
    }

    private static async Task OffModesAsync(CancellationToken cancellationToken)
    {
        (string Label, bool NoCache, bool Release, string? Ci, bool Off)[] rows =
        [
            ("an ordinary run", false, false, null, false),
            ("--no-cache", true, false, null, true),
            ("a release build", false, true, null, true),
            ("CI set to true", false, false, "true", true),
            ("CI set but empty", false, false, string.Empty, true),
        ];
        foreach (var row in rows)
        {
            Check.Equal(row.Off, ProofCache.IsOff(row.NoCache, row.Release, name => name == "CI" ? row.Ci : null), row.Label);
        }

        string root = Repo.NewTempFolder("cache-off");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "fee.agni"), Program, cancellationToken).ConfigureAwait(false);
            ProcessResult noCache = await AgniAsync(root, NoBuildServer, cancellationToken, "verify", "fee.agni", "--no-cache").ConfigureAwait(false);
            ProcessResult server = await AgniAsync(root, BuildServer, cancellationToken, "verify", "fee.agni").ConfigureAwait(false);
            Check.Equal(0, noCache.ExitCode, "verify --no-cache succeeds: " + noCache.Error);
            Check.Equal(noCache.Output, server.Output, "both runs give the same answers");
            Check.True(!Directory.Exists(Path.Combine(root, ".agni")), "neither --no-cache nor a build server writes a cache");
            ProcessResult misplaced = await AgniAsync(root, NoBuildServer, cancellationToken, "run", "fee.agni", "--no-cache").ConfigureAwait(false);
            Check.Equal(2, misplaced.ExitCode, "--no-cache on a command without a cache is a usage error");
            Check.True(misplaced.Error.StartsWith("AGNI3640: 'agni run' keeps no proof cache", StringComparison.Ordinal), "the usage error names its code: " + misplaced.Error);
        }
        finally
        {
            Remove(root);
        }
    }

    private static Task BuildAnswersAsync(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(Program, "build.agni");
        var memory = new MemoryCertificateStore();
        var verified = new CacheTests.ObservedStore(memory);
        Verifier.Verify(program, new VerifyOptions { CertificateStore = verified }, cancellationToken);
        VerificationReport plain = Verifier.VerifyForBuild(program, cancellationToken);
        var cold = new CacheTests.ObservedStore(memory);
        VerificationReport first = Verifier.VerifyForBuild(program, cold, cancellationToken);
        var warm = new CacheTests.ObservedStore(memory);
        VerificationReport second = Verifier.VerifyForBuild(program, warm, cancellationToken);
        Check.True(verified.Writes.Count > 0 && plain.Results.Any(static r => r.Proved), "verify stored proofs and the build proves some checks");
        Check.Equal(0, cold.Hits.Count, "a build never reuses proofs found with the larger verify budget");
        Check.True(cold.Writes.Count > 0 && !cold.Writes.Intersect(verified.Writes).Any(), "a build stores its own proofs apart from verify's");
        Check.True(warm.Hits.ToHashSet().SetEquals(cold.Writes) && warm.Writes.Count == 0, "a second build reuses the first build's proofs");
        Check.Equal(CacheTests.Json(plain), CacheTests.Json(first), "a cold build gives the answers of no cache");
        Check.Equal(CacheTests.Json(plain), CacheTests.Json(second), "a warm build gives the answers of no cache");
        Check.Equal(plain.ProofWork, second.ProofWork, "a warm build charges the same work, so its budget stops at the same place");
        Check.Equal(plain.ProvedSafe.Count, second.ProvedSafe.Count, "the same checks are left out of the compiled program");
        return Task.CompletedTask;
    }

    private static async Task CommandAnswersAsync(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("cache-answers");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "fee.agni"), Program, cancellationToken).ConfigureAwait(false);
            foreach (string command in (string[])["check", "build"])
            {
                cancellationToken.ThrowIfCancellationRequested();
                string[] words = command == "build" ? ["build", "fee.agni", "--msbuild"] : [command, "fee.agni"];
                ProcessResult none = await AgniAsync(root, NoBuildServer, cancellationToken, [.. words, "--no-cache"]).ConfigureAwait(false);
                byte[] plainProgram = await ProgramBytesAsync(root, command, cancellationToken).ConfigureAwait(false);
                ProcessResult cold = await AgniAsync(root, NoBuildServer, cancellationToken, words).ConfigureAwait(false);
                int stored = Entries(Path.Combine(root, ".agni", "cache"));
                ProcessResult warm = await AgniAsync(root, NoBuildServer, cancellationToken, words).ConfigureAwait(false);
                byte[] warmProgram = await ProgramBytesAsync(root, command, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, none.ExitCode, command + " succeeds: " + none.Error);
                Check.True(stored > 0, command + " stored proofs");
                Check.Equal(none, cold, command + ": a cold cache gives the answers of no cache");
                Check.Equal(none, warm, command + ": a warm cache gives the answers of no cache");
                Check.True(plainProgram.AsSpan().SequenceEqual(warmProgram), command + ": the compiled program is the same");
                Remove(Path.Combine(root, ".agni"));
            }
        }
        finally
        {
            Remove(root);
        }
    }

    private static async Task<byte[]> ProgramBytesAsync(string root, string command, CancellationToken cancellationToken)
    {
        string path = Path.Combine(root, "bin", "fee.dll");
        return command == "build" ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : [];
    }

    private static async Task<ProcessResult> AgniAsync(string folder, IReadOnlyDictionary<string, string?> environment, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Tooling.Agni.Program, .. arguments], folder, environment, cancellationToken)
            .ConfigureAwait(false);
        return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
    }

    private static int Entries(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.cert").Count() : 0;

    private static void Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }
}
