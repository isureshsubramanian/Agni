using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryCallerTests
{
    internal const string Caller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            return shop.keep(4)
        }

        fn main() {
            print("{answer()}")
        }

        """;

    internal static readonly string Library = """
        INTENT Keeps the argument.
        pub fn keep(n: Int) -> Int
            requires n >= 0
            ensures result == n
        {
            return n
        }

        pub record Ticket {
            amount: Int
        }

        pub choice Size {
            Small
            Large(amount: Int)
        }

        INTENT Makes a ticket.
        pub fn ticket(n: Int) -> Ticket {
            return Ticket(amount: n)
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private static readonly string RangeLibrary = """
        pub type Qty = Int where value >= 1 and value <= 10
        pub record Line { qty: Qty }
        pub choice Label { Plain }

        INTENT Returns a quantity.
        pub fn keep_qty(q: Qty) -> Qty
            ensures result == q
        {
            return q
        }

        INTENT Returns the supplied lines.
        pub fn lines(items: List<Line>) -> List<Line> { return items }

        INTENT Returns numbers, words and labels at runtime.
        pub fn numbers(items: List<Int>) -> List<Int> { return items }
        INTENT Returns words.
        pub fn words(items: List<Text>) -> List<Text> { return items }
        INTENT Returns labels.
        pub fn labels(items: List<Label>) -> List<Label> { return items }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string RangeCaller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            let qty: shop.Qty = shop.keep_qty(4)
            return qty
        }

        fn main() {
            let lines = shop.lines([shop.Line(qty: answer())])
            print("{lines[0].qty}")
            print("{shop.numbers([1]).length}")
            print("{shop.words(["tea"]).length}")
            print("{shop.labels([shop.Plain]).length}")
        }

        """;

    private const string GeneratedRun = """
        use package "Shop"

        fn f(x: Int) -> Int
            ensures result >= 0
        {
            if x < 0 {
                return x
            }
            return shop.keep(x)
        }

        fn main() {
            print("{f(1)}")
        }

        """;

    private const string UnprovedLimit = """
        use package "Shop"

        fn need_small(n: Int) -> Int
            requires n >= 0 and n <= 100
        {
            return n
        }

        fn main() {
            print("{need_small(shop.keep(4))}")
        }

        """;

    private const string PackageRun = """
        use package "Shop"

        fn pick(xs: List<Int>) -> Int
            ensures result >= -5
        {
            return 5
        }

        fn main() {
            print("{shop.keep(pick([1]))}")
        }

        """;

    private static readonly string RecordLibrary = """
        pub record Line {
            amount: Int

            fn raw() -> Int { return amount }

            INTENT Keeps the amount if it is nonnegative.
            pub fn total() -> Int
                requires amount >= 0
                ensures result == amount
            {
                return amount
            }

            INTENT Tells whether the line is free.
            pub fn is_free() -> Bool { return raw() == 0 }
        }
        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string RecordCaller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            let line = shop.Line(amount: 4)
            return line.total()
        }

        fn main() {
            print("{answer()}")
            let line = shop.Line(amount: 0)
            print("{line.is_free()}")
        }

        test "a packaged record function" {
            assert answer() == 4
        }
        """;

    [Test]
    private static async Task Callers_are_checked_against_the_packaged_contract(CancellationToken cancellationToken)
    {
        (string Name, string Source, bool ReplaceSource, string Command, int Exit, string Expected)[] rows =
        [
            ("proved without source", Caller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("caller breaks requires", Caller.Replace("keep(4)", "keep(-1)", StringComparison.Ordinal), false, "verify", 1, "Broken    shop.keep  requires n >= 0"),
            ("plain runtime call and public data", Caller.Replace("print(\"{answer()}\")", "print(\"{shop.ticket(answer()).amount}\")\n    print(\"{shop.Ticket(amount: 7).amount}\")\n    print(\"{shop.Large(amount: 9)}\")", StringComparison.Ordinal), false, "run", 0, "4\n7\n"),
            ("range and list signatures run", RangeCaller, true, "run", 0, "4\n1\n1\n1\n"),
            ("range return keeps proved ensures", RangeCaller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("range argument is checked in caller", RangeCaller.Replace("keep_qty(4)", "keep_qty(0)", StringComparison.Ordinal), true, "check", 1, "does not fit Qty"),
            ("guarded record ensures are ignored", RecordCaller, true, "verify", 0, "not sure  main.answer  ensures result == 4"),
            ("record ensures without source", RecordCaller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("record receiver breaks requires", RecordCaller.Replace("amount: 4", "amount: -1", StringComparison.Ordinal), true, "verify", 1, "Broken    shop.Line.total  requires amount >= 0"),
            ("record requires stops at runtime", RecordCaller.Replace("amount: 4", "amount: -1", StringComparison.Ordinal), true, "run", 70, "requires amount >= 0 of shop.Line.total"),
            ("record functions run with and without requires", RecordCaller, true, "run", 0, "4\ntrue"),
            ("older dotted DLL entries still run", RecordCaller, true, "run", 0, "4\ntrue"),
            ("record functions work in compiled tests", RecordCaller, true, "test", 0, "a packaged record function"),
            ("record functions link in a build", RecordCaller, true, "build", 0, "bin/main.dll"),
            ("a private record function is not pub", RecordCaller.Replace("line.total()", "line.raw()", StringComparison.Ordinal), true, "check", 1, "'raw' inside 'shop.Line' is not pub"),
            ("an unknown record function stays unknown", RecordCaller.Replace("line.total()", "line.missing()", StringComparison.Ordinal), true, "check", 1, "has no function named 'missing'"),
            ("package helper fits stay in the package", "use package \"Shop\"\nfn main() {}\n", false, "verify --all-proved --json", 0, string.Empty),
            ("unproved ensures are ignored", Caller, false, "verify", 0, "not sure  main.answer  ensures result == 4"),
            ("the checker does not run package code", PackageRun, false, "verify", 0, "main() was run, but it calls package code the checker does not run, so it is not reported as broken"),
            ("generated inputs that reach package code are skipped, others are tried", GeneratedRun, false, "test --generated", 1, "BROKEN      f  (failed on input"),
            ("generated inputs that reach package code are counted apart", GeneratedRun.Replace("return x\n", "return 0\n", StringComparison.Ordinal), false, "test --generated", 0, "more reached package code, which the checker does not run)"),
            ("an unproved package promise gives no limit", UnprovedLimit, false, "verify", 0, "it depends on what shop.keep returns, which has no known lower limit: no Proved promise of the package gives one"),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async ct =>
            {
                using CliKit kit = CliKit.Open("library-caller");
                string source = row.Name switch
                {
                    "package helper fits stay in the package" => RangeLibrary
                        + new string('/', 2) + " Returns the supplied count.\npub fn guarded(n: Int) -> Int\n    requires n >= 1 and n <= 10\n    ensures result == keep_qty(n)\n{ return n }\n",
                    "unproved ensures are ignored" or "an unproved package promise gives no limit" => Library.Replace("    return n\n", "    var total = 0\n    while total < n {\n        total = total + 1\n    }\n    return total\n", StringComparison.Ordinal),
                    "guarded record ensures are ignored" => RecordLibrary.Replace("return amount\n", "return raw()\n", StringComparison.Ordinal),
                    _ when row.Source.Contains("shop.Line(amount:", StringComparison.Ordinal) => RecordLibrary,
                    _ when row.Source.Contains("shop.Qty", StringComparison.Ordinal) => RangeLibrary,
                    _ => Library,
                };
                await PrepareAsync(kit, "1.0.0", source, ct).ConfigureAwait(false);
                if (row.ReplaceSource)
                {
                    ChangeSource(kit, "1.0.0", null);
                }

                if (row.Name == "older dotted DLL entries still run")
                {
                    UseDottedEntry(kit, "1.0.0");
                }

                await kit.WriteAsync("main.agni", row.Source, ct).ConfigureAwait(false);
                string[] words = row.Command.Split(' ');
                ProcessResult result = await kit.AgniAsync(ct, [words[0], "main.agni", .. words[1..]]).ConfigureAwait(false);
                Check.Equal(row.Exit, result.ExitCode, result.Output + result.Error);
                if (row.Name == "package helper fits stay in the package")
                {
                    using JsonDocument json = JsonDocument.Parse(result.Output);
                    Check.Equal(0, json.RootElement.GetProperty("rangeFits").GetArrayLength(), row.Name);
                }
                else
                {
                    Check.Contains(row.Expected, result.Output + result.Error);
                }

                Check.True(!(result.Output + result.Error).Contains("$package$", StringComparison.Ordinal), result.Output + result.Error);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Audit_and_approval_track_library_promises(CancellationToken cancellationToken)
    {
        foreach (string row in new[] { "audit and approval", "same count with changed package", "re-verify changed source" })
        {
            await TestRows.RunAsync(row, async ct =>
            {
                using CliKit kit = CliKit.Open("library-assumptions");
                await PrepareAsync(kit, "1.0.0", Library, ct).ConfigureAwait(false);
                await kit.WriteAsync("main.agni", Caller, ct).ConfigureAwait(false);
                if (row == "re-verify changed source")
                {
                    await VerifyDependencyAsync(kit, ct).ConfigureAwait(false);
                    await PrepareAsync(kit, "1.1.0", Library, ct).ConfigureAwait(false);
                    ChangeSource(kit, "1.1.0", Library.Replace("return n", "return 0", StringComparison.Ordinal));
                    ProcessResult disagreed = await kit.AgniAsync(ct, "verify", "main.agni", "--libraries").ConfigureAwait(false);
                    Check.Equal(1, disagreed.ExitCode, disagreed.Output + disagreed.Error);
                    Check.Contains("AGNI3628", disagreed.Error);
                    Check.Contains("recorded Proved, re-verified Broken", disagreed.Error);
                    await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\nShop = \"1.1.0\"\n", ct).ConfigureAwait(false);
                    ProcessResult conflict = await kit.AgniAsync(ct, "check", "through_middle.agni").ConfigureAwait(false);
                    Check.Equal(2, conflict.ExitCode, conflict.Output + conflict.Error);
                    Check.Contains("AGNI3677", conflict.Error);
                    return;
                }

                ProcessResult approved = await kit.AgniAsync(ct, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
                if (row == "same count with changed package")
                {
                    await PrepareAsync(kit, "1.1.0", Library.Replace("result == n", "result >= n", StringComparison.Ordinal), ct).ConfigureAwait(false);
                    ProcessResult refused = await kit.AgniAsync(ct, "build", "main.agni").ConfigureAwait(false);
                    Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
                    Check.Contains("AGNI3629", refused.Error);
                    ProcessResult changed = await kit.AgniAsync(ct, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, changed.ExitCode, changed.Output + changed.Error);
                    Check.Contains("added library assumption: shop 1.1.0, keep, ensures result >= n (Proved)", changed.Output);
                    Check.Contains("removed library assumption: shop 1.0.0, keep, ensures result == n (Proved)", changed.Output);
                    return;
                }

                ProcessResult audit = await kit.AgniAsync(ct, "audit", "main.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, audit.ExitCode, audit.Output + audit.Error);
                using JsonDocument json = JsonDocument.Parse(audit.Output);
                JsonElement assumption = json.RootElement.GetProperty("libraryAssumptions").EnumerateArray().Single();
                Check.Equal("shop", assumption.GetProperty("library").GetString());
                Check.Equal("1.0.0", assumption.GetProperty("version").GetString());
                Check.Equal("keep", assumption.GetProperty("function").GetString());
                Check.Equal("ensures result == n", assumption.GetProperty("promise").GetString());
                Check.Equal("Proved", assumption.GetProperty("verdict").GetString());
                string baseline = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "main.baseline.json"), ct).ConfigureAwait(false);
                using JsonDocument locked = JsonDocument.Parse(baseline);
                Check.Equal(1, locked.RootElement.GetProperty("assumptionCount").GetInt32());
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task VerifyDependencyAsync(CliKit kit, CancellationToken cancellationToken)
    {
        const string Middle = """
            use package "Shop"

            INTENT Keeps a nonnegative quantity.
            pub fn keep(n: Int) -> Int
                requires n >= 0
                ensures result == n
            {
                return shop.keep(n)
            }

            """;
        await kit.WriteAsync("agni.toml", "name = \"middle\"\nversion = \"1.0.0\"\nkind = \"library\"\n\n[packages]\nShop = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("middle.agni", Middle.Replace("INTENT", new string('/', 2), StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult packed = await kit.AgniAsync(cancellationToken, "build", "middle.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
        string archive = Path.Combine(kit.Folder, "feed", "middle.1.0.0.nupkg");
        File.Move(Path.Combine(kit.Folder, "bin", "middle.1.0.0.nupkg"), archive);
        LibraryPackageRead package = LibraryPackages.Read(archive);
        Check.True(package.IsValid, string.Join("\n", package.Problems));
        Check.Equal("[1.0.0]", package.Package!.Dependencies.Single(d => d.Id == "Shop").Version);
        await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        string throughMiddle = Caller.Replace("Shop", "middle", StringComparison.Ordinal).Replace("shop.keep", "middle.keep", StringComparison.Ordinal);
        await kit.WriteAsync("through_middle.agni", throughMiddle, cancellationToken).ConfigureAwait(false);
        ProcessResult agreement = await kit.AgniAsync(cancellationToken, "verify", "through_middle.agni", "--libraries").ConfigureAwait(false);
        Check.Equal(0, agreement.ExitCode, agreement.Output + agreement.Error);
        Check.Contains("Proved    through_middle.answer  ensures result == 4", agreement.Output);
    }

    internal static async Task PrepareAsync(CliKit kit, string version, string source, CancellationToken cancellationToken)
    {
        string feed = Path.Combine(kit.Folder, "feed");
        Directory.CreateDirectory(feed);
        string config = $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="cache" /></config>
              <packageSources><clear /><add key="local" value="{feed}" /></packageSources>
            </configuration>
            """;
        await kit.WriteAsync("nuget.config", config, cancellationToken).ConfigureAwait(false);
        var runtime = typeof(Agni.Runtime.SourceLocation).Assembly;
        string runtimeVersion = runtime.GetName().Version!.ToString(3);
        ImmutableArray<byte> runtimeBytes = [.. await File.ReadAllBytesAsync(runtime.Location, cancellationToken).ConfigureAwait(false)];
        byte[] package = LibraryPackages.Write(new LibraryPackageContent("Agni.Runtime", runtimeVersion, "net11.0", [], runtimeBytes, [], []));
        await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName("Agni.Runtime", runtimeVersion)), package, cancellationToken).ConfigureAwait(false);

        await kit.WriteAsync("agni.toml", $"name = \"shop\"\nversion = \"{version}\"\nkind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        string path = await kit.WriteAsync("shop.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, built.Output + built.Error);
        string file = LibraryPackages.FileName("shop", version);
        File.Move(Path.Combine(kit.Folder, "bin", file), Path.Combine(feed, file));
        File.Delete(path);
        await kit.WriteAsync("agni.toml", $"name = \"buyer\"\n\n[packages]\nShop = \"{version}\"\n", cancellationToken).ConfigureAwait(false);
    }

    private static void UseDottedEntry(CliKit kit, string version)
    {
        string archive = Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", version));
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        const string Dll = "lib/net11.0/shop.dll";
        ZipArchiveEntry entry = zip.GetEntry(Dll)!;
        using var image = new MemoryStream();
        using (Stream input = entry.Open())
        {
            input.CopyTo(image);
        }

        image.Position = 0;
        using var pe = new PEReader(image);
        MetadataReader metadata = pe.GetMetadataReader();
        StringHandle name = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
            .Single(method => metadata.StringComparer.Equals(method.Name, "Line_total")).Name;
        int offset = pe.PEHeaders.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.String)
            + MetadataTokens.GetHeapOffset(name);
        byte[] bytes = image.ToArray();
        bytes[offset + "Line".Length] = (byte)'.';
        entry.Delete();
        using Stream output = zip.CreateEntry(Dll).Open();
        output.Write(bytes);
    }

    internal static void ChangeSource(CliKit kit, string version, string? source)
    {
        string archive = Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", version));
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        zip.GetEntry("agni/source/shop.agni")!.Delete();
        if (source is not null)
        {
            using Stream output = zip.CreateEntry("agni/source/shop.agni").Open();
            output.Write(Encoding.UTF8.GetBytes(source));
        }
    }
}
