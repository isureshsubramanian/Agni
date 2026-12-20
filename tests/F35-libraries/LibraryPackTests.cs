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
        + "pub fn next(n: Int) -> Int\n    ensures result > n\n{\n    return n + 1\n}\n";

    [Test]
    private static async Task Pack_writes_what_the_package_holds(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("what the package holds", Package_holds_the_library_sources_and_certificates),
            ("the contract read back from the built library", Contract_reads_back_from_the_built_library),
            ("a library without main builds", Library_without_main_builds),
            ("same sources in two folders give identical packages", Same_sources_in_two_folders_give_identical_packages),
        ];
        foreach ((string label, Func<CancellationToken, Task> checkCase) in rows)
        {
            await TestRows.RunAsync(label, checkCase, cancellationToken).ConfigureAwait(false);
        }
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
