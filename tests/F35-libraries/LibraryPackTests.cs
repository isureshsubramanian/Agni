using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Agni.Kernel;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryPackTests
{
    private static readonly string Note = new('/', 2);

    private const string Project = "name = \"shop\"\nversion = \"1.2.0\"\nkind = \"library\"\n\n[packages]\nHumanizer = \"2.14.1\"\n";

    private static readonly string Source =
        Note + " Keeps a number inside the range from low to high.\n"
        + "pub fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n    ensures result >= low and result <= high\n{\n"
        + "    if n < low {\n        return low\n    }\n    if n > high {\n        return high\n    }\n    return n\n}\n\n"
        + Note + " Gives a number one larger, kept below the top.\n"
        + "pub fn next(n: Int) -> Int\n    requires n < 1000\n    ensures result > n\n{\n    return n + 1\n}\n";

    [Test]
    private static async Task Pack_writes_what_the_package_holds(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("what the package holds", Package_holds_the_library_sources_and_certificates),
            ("the contract read back from the built library", Contract_reads_back_from_the_built_library),
            ("a library without main builds", Library_without_main_builds),
            ("same sources in two folders give identical packages", Same_sources_in_two_folders_give_identical_packages),
            ("a Broken promise refuses the library build", Broken_promise_refuses_the_library_build),
            ("only range fits outside tests can refuse a library build", async token =>
            {
                using CliKit kit = await LibraryAsync("test-range-fit", token).ConfigureAwait(false);
                const string qty = "type Qty = Int where value > 0\n";
                const string fit = " { var n = 0\n let q: Qty = n\n print(\"{q}\") }\n";
                (string Declaration, bool Builds)[] cases =
                [
                    ("test \"fit\"", true),
                    ("fn fit()", false),
                ];
                foreach (var (declaration, builds) in cases)
                {
                    await kit.WriteAsync("shop.agni", qty + declaration + fit, token).ConfigureAwait(false);
                    foreach (string[] command in new[] { new[] { "build", "shop.agni" }, ["build", "shop.agni", "--pack"] })
                    {
                        ProcessResult result = await kit.AgniAsync(token, command).ConfigureAwait(false);
                        Check.Equal(builds ? 0 : 1, result.ExitCode, result.Output + result.Error);
                        if (builds)
                        {
                            Check.Contains("Built the library shop", result.Output);
                        }
                        else
                        {
                            Check.Contains("AGNI3630", result.Error);
                            Check.Contains("value fits Qty where value > 0", result.Error);
                        }
                    }
                }
            }),
            ("test calls and test-local functions cannot refuse a library build", async token =>
            {
                using CliKit kit = await LibraryAsync("test-only-checks", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\n"
                    + "fn positive(n: Int) -> Int\n requires n > 0\n{ return n }\n"
                    + "test \"requires\" { print(\"{positive(0)}\") }\n"
                    + "test \"lambda\" { let fit = fn(n: Int) -> Qty { return n }\n print(\"{fit(0)}\") }\n"
                    + "test \"assert\" { assert false }\n"
                    + "test \"arithmetic\" { var zero = 0\n print(\"{1 / zero}\") }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Output + result.Error);
                Check.Contains("Packed shop", result.Output);
                Check.DoesNotContain("AGNI3630", result.Error);
            }),
            ("a leading test does not hide helpers used by library code", async token =>
            {
                using CliKit kit = await LibraryAsync("test-before-library-code", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "test \"first\" { print(\"ok\") }\n"
                    + "fn find() -> Bool\n ensures result\n{ let items = [1, 2]\n return items.contains(0) }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("in find, the promise 'ensures result' is Broken", result.Error);
            }),
            ("a Broken range fit refuses the library build", async token =>
            {
                using CliKit kit = await LibraryAsync("broken-range-fit", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "pub type Qty = Int where value > 0\n"
                    + Note + " Converts a number to a quantity.\npub fn as_qty(n: Int) -> Qty { return n }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("value fits Qty where value > 0", result.Error);
                Check.DoesNotContain("Packed shop", result.Output);
            }),
            ("a range fit stop in a requires refuses the library build", async token =>
            {
                using CliKit kit = await LibraryAsync("broken-requires-fit", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\nfn take(q: Qty) -> Int { return q }\n"
                    + Note + " Checks a quantity.\npub fn under_limit(x: Int) -> Int\n    requires x <= 0\n    requires take(x) <= 10\n{ return x }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("value fits Qty where value > 0", result.Error);
                Check.DoesNotContain("Packed shop", result.Output);
            }),
            ("a private range in a public signature is rejected on the library alone", Private_range_is_rejected),
            ("an unsupported parameter refuses the package", Unsupported_parameter_refuses_the_package),
            ("a mutating record function refuses the package", Mutating_record_function_refuses_the_package),
            ("public record function names cannot clash in a package", Record_function_name_clash_refuses_the_package),
            ("a record promise cannot refer to a private helper", Private_record_promise_refuses_the_package),
        ];
        foreach ((string label, Func<CancellationToken, Task> checkCase) in rows)
        {
            await TestRows.RunAsync(label, checkCase, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Private_range_is_rejected(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("private-range", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\n"
            + "pub record Line { qty: Qty }\n"
            + Note + " Keeps the quantity.\npub fn keep_qty(q: Qty) -> Int { return q }\n", cancellationToken).ConfigureAwait(false);
        foreach (string[] command in new[] { new[] { "check", "shop.agni" }, ["verify", "shop.agni"], ["build", "shop.agni"], ["build", "shop.agni", "--pack"] })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command).ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, result.Output + result.Error);
            Check.Contains("AGNI3564: The private type 'Qty' cannot appear in a public function's signature.", result.Error);
            Check.Contains("AGNI3564: The private type 'Qty' cannot appear in a public record's field.", result.Error);
        }
    }

    private static async Task Unsupported_parameter_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("unsupported-parameter", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Note + " Ignores an optional count.\npub fn ignore_count(n: Int?) -> Int { return 0 }\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.True(result.ExitCode != 0, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("The parameter 'n: Int?' of 'ignore_count' cannot be imported.", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Mutating_record_function_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("mutating-record", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "pub record Line {\n    qty: Int\n    "
            + Note + " Resets the quantity.\n    pub mut fn reset() { qty = 0 }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("shop.agni:4:1:", result.Error);
        Check.Contains("Line.reset", result.Error);
        Check.Contains("make it a non-mutating 'pub fn'", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Record_function_name_clash_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("record-name-clash", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "use other\npub record Line_x {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn total() -> Int { return qty }\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("other.agni", "pub record Line {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn x_total() -> Int { return qty }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("Line.x_total", result.Error);
        Check.Contains("Line_x.total", result.Error);
        Check.Contains("same .NET name 'Line_x_total'. Rename one", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Private_record_promise_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("private-record-promise", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "fn minimum() -> Int { return 0 }\npub record Line {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn total() -> Int\n        requires qty >= minimum()\n    { return qty }\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("shop.agni:6:1:", result.Error);
        Check.Contains("A promise of 'Line.total' uses the private function 'minimum'", result.Error);
        Check.Contains("Make 'minimum' pub, or write the promise without it.", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task<CliKit> LibraryAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(name);
        await kit.WriteAsync("agni.toml", Project, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Source, cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static async Task Package_holds_the_library_sources_and_certificates(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-pack", cancellationToken).ConfigureAwait(false);
        ProcessResult first = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, "exit code: " + first.Error);
        Check.Contains("Packed shop 1.2.0 into bin/shop.1.2.0.nupkg.", first.Output);
        string packagePath = Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg");
        byte[] bytes = await File.ReadAllBytesAsync(packagePath, cancellationToken).ConfigureAwait(false);

        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            string[] names = [.. zip.Entries.Select(static e => e.FullName)];
            Check.SameItems(names.Order(StringComparer.Ordinal), names, "entries are sorted");
            Check.True(zip.Entries.All(static e => e.LastWriteTime.Year == 2000), "fixed timestamps");
            Check.SameItems(["agni/source/shop.agni", "lib/net11.0/shop.dll", "shop.nuspec"],
                names.Where(static n => !n.StartsWith("agni/certificates/", StringComparison.Ordinal)), "the source, the library and the .nuspec");
            using var nuspecReader = new StreamReader(zip.GetEntry("shop.nuspec")!.Open(), Encoding.UTF8);
            string nuspec = await nuspecReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            Check.Contains("<id>shop</id>", nuspec);
            Check.Contains("<version>1.2.0</version>", nuspec);
            Check.Contains("<group targetFramework=\"net11.0\">", nuspec);
            Check.Contains("<dependency id=\"Agni.Runtime\" version=\"" + typeof(Agni.Runtime.SourceLocation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0] + "\" />", nuspec);
            Check.Contains("<dependency id=\"Humanizer\" version=\"2.14.1\" />", nuspec);
        }

        LibraryPackageRead read = LibraryPackages.Read(packagePath);
        Check.True(read.IsValid, "the package reads back: " + string.Join("; ", read.Problems));
        LibraryPackage package = read.Package!;
        Check.Equal("shop", package.Id);
        Check.Equal("1.2.0", package.Version);
        Check.SameItems(["shop.agni"], package.Sources.Select(static s => s.Name), "source files");
        Check.Equal(Source, package.Sources[0].Text, "source text");
        Check.True(package.Certificates.Count > 0, "Proved promises carry certificates");
        Check.True(package.Certificates.All(static c => c.Name.StartsWith("clamp-ensures-", StringComparison.Ordinal) || c.Name.StartsWith("next-ensures-", StringComparison.Ordinal)),
            "certificates come only from Proved promises: " + string.Join(", ", package.Certificates.Select(static c => c.Name)));
        Check.True(package.Certificates.Any(static c => c.Name.StartsWith("clamp-ensures-", StringComparison.Ordinal)), "clamp's ensures has certificates");
        Check.True(!package.Certificates.Any(static c => c.Name.Contains("requires", StringComparison.Ordinal)), "the requires with no caller is not Proved and has no certificate");
        foreach (LibraryPackageFile certificate in package.Certificates)
        {
            using JsonDocument goal = JsonDocument.Parse(certificate.Text);
            JsonElement root = goal.RootElement;
            string[] assumptions = [.. root.GetProperty("assumptions").EnumerateArray().Select(static a => a.GetString()!)];
            KernelResult recheck = ProofKernel.Check(root.GetProperty("goal").GetString()!, assumptions, root.GetProperty("certificate").GetString()!);
            Check.True(recheck.IsAccepted, certificate.Name + " is accepted again by the kernel: " + recheck.Reason);
        }

        ProcessResult second = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, second.ExitCode, "second exit code: " + second.Error);
        byte[] again = await File.ReadAllBytesAsync(packagePath, cancellationToken).ConfigureAwait(false);
        Check.True(bytes.AsSpan().SequenceEqual(again), "the same input gives an identical package");

        byte[] broken = [.. bytes];
        broken[0] = (byte)'X';
        Check.True(LibraryPackages.Read(broken).Problems.Single().StartsWith("AGNI3626: ", StringComparison.Ordinal), "a damaged package is refused");
    }

    private static async Task Contract_reads_back_from_the_built_library(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-contract", cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "exit code: " + built.Error);
        string dll = Path.Combine(kit.Folder, "bin", "shop.dll");
        LibraryContractRead read = LibraryAssemblies.ReadContract(dll);
        Check.True(read.IsValid, "the contract reads back: " + string.Join("; ", read.Problems));
        LibraryContract contract = read.Contract!;
        Check.Equal("shop", contract.Library);
        Check.SameItems(["clamp", "next"], contract.Functions.Select(static f => f.Name), "pub functions");
        Check.SameItems(["requires low <= high Guarded", "ensures result >= low and result <= high Proved"],
            contract.Functions[0].Promises.Select(static p => p.Text + " " + Verdicts.Name(p.Verdict)), "verdicts from verify");

        byte[] image = await File.ReadAllBytesAsync(dll, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext("l2-contract", isCollectible: true);
        try
        {
            Assembly assembly = context.LoadFromStream(new MemoryStream(image));
            Check.Equal("shop", assembly.GetName().Name);
            Check.True(assembly.GetType("Shop.shop") is not null, "the class sits in the project namespace");
            using Stream resource = assembly.GetManifestResourceStream(LibraryAssemblies.ContractResourceName)!;
            using var copy = new MemoryStream();
            await resource.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            Check.Equal(Encoding.UTF8.GetString(LibraryContracts.Write(contract)), Encoding.UTF8.GetString(copy.ToArray()), ".NET sees the same embedded contract");
        }
        finally
        {
            context.Unload();
        }

        byte[] newer = [.. image];
        byte[] marker = Encoding.UTF8.GetBytes("\"formatVersion\": 1");
        int at = newer.AsSpan().IndexOf(marker);
        newer[at + marker.Length - 1] = (byte)'9';
        Check.True(LibraryAssemblies.ReadContract(newer).Problems.Single().StartsWith("AGNI3625: The library contract uses format version 9", StringComparison.Ordinal), "a newer contract is refused");
        Check.True(LibraryAssemblies.ReadContract(new byte[] { 1, 2, 3 }).Problems.Single().StartsWith("AGNI3624: ", StringComparison.Ordinal), "an unreadable file is refused");
        string runtime = Path.Combine(kit.Folder, "bin", "Agni.Runtime.dll");
        Check.True(LibraryAssemblies.ReadContract(runtime).Problems.Single().StartsWith("AGNI3623: ", StringComparison.Ordinal), "a library without a contract is refused");
        using var pe = new PEReader(new MemoryStream(image));
        Check.SameItems([LibraryAssemblies.ContractResourceName],
            pe.GetMetadataReader().ManifestResources.Select(h => pe.GetMetadataReader().GetString(pe.GetMetadataReader().GetManifestResource(h).Name)), "one embedded resource");
    }

    private static async Task Broken_promise_refuses_the_library_build(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l7-broken", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Source.Replace("    return n + 1\n", "    return n\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        string bin = Path.Combine(kit.Folder, "bin");
        foreach (string[] options in new[] { Array.Empty<string>(), ["--pack"], ["--json"], ["--pack", "--json"] })
        {
            ProcessResult refused = await kit.AgniAsync(cancellationToken, ["build", "shop.agni", .. options]).ConfigureAwait(false);
            string shown = string.Join(" ", options);
            Check.Equal(1, refused.ExitCode, shown + " exit code: " + refused.Output + refused.Error);
            Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), shown + " writes nothing into bin/");
            string said = refused.Error;
            if (options.Contains("--json"))
            {
                using JsonDocument doc = JsonDocument.Parse(refused.Output);
                Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), shown + " status");
                said = string.Join("\n", doc.RootElement.GetProperty("diagnostics").EnumerateArray()
                    .Select(static d => d.GetProperty("code").GetString() + ": " + d.GetProperty("message").GetString()));
            }

            Check.Contains("AGNI3630", said);
            Check.Contains("in next, the promise 'ensures result > n' is Broken, for example by next with n = ", said);
            Check.True(!said.Contains("clamp", StringComparison.Ordinal), shown + " names only the Broken promise: " + said);
        }

        ProcessResult msbuild = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(1, msbuild.ExitCode, "MSBuild exit code: " + msbuild.Error);
        Check.Contains("shop.agni(18,5): error AGNI3630: ", msbuild.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "MSBuild mode writes nothing into bin/");

        await kit.WriteAsync("shop.agni", Note + " Doubles a number.\npub fn twice(n: Int) -> Int {\n    return n * 2\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult overflow = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(1, overflow.ExitCode, "a Broken overflow check refuses the library: " + overflow.Output + overflow.Error);
        Check.Contains("shop.agni:3:14: error AGNI3630: The library is not built: in twice, the arithmetic check '*' at line 3, column 14 cannot overflow is Broken, for example by twice with n = ", overflow.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "a Broken overflow check writes nothing into bin/");

        await kit.WriteAsync("shop.agni", Note + " Keeps a number.\npub fn keep(n: Int) -> Int\n    ensures result > 5\n    ensures result > 0\n{\n    return n\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult lines = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, lines.ExitCode, "two Broken promise lines refuse the library: " + lines.Output + lines.Error);
        Check.Equal(2, lines.Error.Split("error AGNI3630").Length - 1, "one AGNI3630 for each Broken line, also the line that leans on the first: " + lines.Error);
        Check.Contains("in keep, the promise 'ensures result > 0' is Broken, for example by keep with n = ", lines.Error);

        await kit.WriteAsync("shop.agni", Note + " Gives a start value.\npub fn start() -> Int\n    ensures result > 0\n{\n    var n = 0\n    for i in 0..3 {\n        n = n + i\n    }\n    return n - 3\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult start = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, start.ExitCode, "a Broken function with no parameters refuses the library: " + start.Output + start.Error);
        Check.Contains("error AGNI3630: The library is not built: in start, the promise 'ensures result > 0' is Broken", start.Error);

        await kit.WriteAsync("shop.agni", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "a library whose requires is not proved still builds: " + built.Error);
        Check.True(File.Exists(Path.Combine(bin, "shop.1.2.0.nupkg")), "the package is written once nothing is Broken");
    }

    private static async Task Library_without_main_builds(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-nomain", cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "exit code: " + built.Output + built.Error);
        using JsonDocument doc = JsonDocument.Parse(built.Output);
        Check.Equal("built", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal("library", doc.RootElement.GetProperty("kind").GetString(), "kind");
        Check.True(File.Exists(Path.Combine(kit.Folder, "bin", "shop.dll")), "bin/shop.dll is written");
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package without --pack");
        using var pe = new PEReader(File.OpenRead(Path.Combine(kit.Folder, "bin", "shop.dll")));
        Check.True(!pe.PEHeaders.IsExe, "a library has no entry point");

        await kit.WriteAsync("agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        ProcessResult program = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, program.ExitCode, "a program project still needs main");
        Check.Contains("has no main, so there is no program to build", program.Error);
    }

    private static async Task Same_sources_in_two_folders_give_identical_packages(CancellationToken cancellationToken)
    {
        using CliKit first = await LibraryAsync("l8-here", cancellationToken).ConfigureAwait(false);
        using CliKit second = await LibraryAsync("l8-somewhere-else-deeper", cancellationToken).ConfigureAwait(false);

        ProcessResult one = await first.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, one.ExitCode, "first exit code: " + one.Error);
        ProcessResult two = await second.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, two.ExitCode, "second exit code: " + two.Error);
        foreach (string file in new[] { "shop.dll", "shop.pdb", "shop.1.2.0.nupkg" })
        {
            byte[] here = await File.ReadAllBytesAsync(Path.Combine(first.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            byte[] there = await File.ReadAllBytesAsync(Path.Combine(second.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            Check.True(here.AsSpan().SequenceEqual(there), file + " is byte-identical in both folders");
        }
    }
}
