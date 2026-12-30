using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using AgniTool = Agni.Tests.Tooling.Agni;

namespace Agni.Tests.NugetBuild;

internal static class SdkBuildTests
{
    private static readonly string[] DatabasePackages = ["Agni.Sql", "Agni.Sqlite", "Agni.Postgres", "Agni.SqlServer"];

    private static readonly string[] LibraryPackages = [.. DatabasePackages, "Agni.Redis"];

    [Test(TimeoutSeconds = 240)]
    private static Task Dotnet_build_uses_the_Agni_SDK(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("build, run and clean a program", BuildProgramAsync),
                ("publish and reference the exact database runtimes", PublishDatabaseAsync),
                ("report an error at its source location", ReportErrorAsync),
                ("report a missing agni.toml, an ignored TargetFramework and failed builds without MSBuild's own lines", ReportProjectMistakesAsync),
                ("build and call an Agni library from C#", BuildReferenceAsync),
                ("report the failing C# list item and field at its parameter", ReportListFieldAsync),
                ("call a program built from main.agni in inventory.agniproj from C# as Inventory.main", CallProgramByFileClassAsync),
                ("build a library with no main.agni and pass it an AgniList from C# with only a ProjectReference", BuildLibraryWithoutMainAsync),
                ("pack the eight release packages and keep the release workflow manual", PackReleaseAsync),
            ],
            cancellationToken);

    private static async Task BuildProgramAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        string project = await kit.ProjectAsync("fn main() { print(\"from Agni\") }", "", cancellationToken).ConfigureAwait(false);
        ProcessResult minimal = await kit.SucceedAsync(["build", project, "-v:m"], cancellationToken).ConfigureAwait(false);
        Check.DoesNotContain("Agni build", minimal.Output);
        ProcessResult normal = await kit.SucceedAsync(["build", project, "-v:n"], cancellationToken).ConfigureAwait(false);
        Check.Contains("shop -> " + RealFolder(kit.Folder, "shop", "bin", "shop.dll"), normal.Output);
        Check.DoesNotContain("--msbuild", normal.Output);
        await kit.CheckOutputAsync(Path.Combine("shop", "bin", "shop.dll"), "from Agni", cancellationToken).ConfigureAwait(false);

        ProcessResult detailed = await kit.SucceedAsync(["build", project, "-t:Rebuild", "-v:d"], cancellationToken).ConfigureAwait(false);
        Check.Contains("Built main.agni into ", detailed.Output);
        Check.DoesNotContain("--msbuild", detailed.Output);

        string bin = Path.Combine(kit.Folder, "shop", "bin");
        string unrelated = Path.Combine(bin, "keep.txt");
        await File.WriteAllTextAsync(unrelated, "keep", cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["clean", project], cancellationToken).ConfigureAwait(false);
        Check.SameItems(["keep.txt"], Directory.GetFiles(bin).Select(Path.GetFileName), "cleaned output");

        const string ReservedProject = "shop/aGNI.sQL.agniproj";
        await kit.WriteAsync(ReservedProject, """<Project Sdk="Agni.Sdk/1.0.0" />""", cancellationToken).ConfigureAwait(false);
        string bundled = Path.Combine(bin, "aGNI.sQL.dll");
        await File.WriteAllTextAsync(bundled, "keep", cancellationToken).ConfigureAwait(false);
        foreach (string target in new[] { "build", "clean" })
        {
            ProcessResult refused = await kit.DotnetAsync([target, ReservedProject], cancellationToken).ConfigureAwait(false);
            Check.True(refused.ExitCode != 0, target + " refuses a reserved assembly name");
            Check.Contains("aGNI.sQL is reserved for the bundled library", refused.Output);
            Check.Equal("keep", await File.ReadAllTextAsync(bundled, cancellationToken).ConfigureAwait(false), "the bundled filename is protected");
        }
    }

    private static async Task PublishDatabaseAsync(CancellationToken cancellationToken)
    {
        foreach (string? opening in new[] { null, "sqlite.open()" })
        {
            using var kit = new SdkFixture();
            bool database = opening is not null;
            string source = opening switch
            {
                null => "fn main() { print(\"plain\") }",
                _ => "use package \"Agni.Sql\"\nuse package \"Agni.Sqlite\"\nuse package \"Agni.Postgres\"\nasync fn main() { let found = await sqlite.open() }",
            };
            source += "\n" + new string('/', 2) + " Returns one.\npub fn one() -> Int { return 1 }\n";
            string project = await kit.ProjectAsync(source, database ? "[database]\nkind = \"sqlite\"\n" : "", cancellationToken).ConfigureAwait(false);
            await kit.SucceedAsync(["build", project], cancellationToken).ConfigureAwait(false);
            string[] expected = database ? ["Agni.Sql", "Agni.Sqlite"] : [];
            void CheckDatabaseFiles(string folder, string label) =>
                Check.SameItems(expected, DatabasePackages.Where(name => File.Exists(Path.Combine(folder, name + ".dll"))), label);

            CheckDatabaseFiles(Path.Combine(kit.Folder, "shop", "bin"), "SDK build");

            await kit.WriteAsync("client/client.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net11.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../shop/shop.agniproj" />
                  </ItemGroup>
                </Project>
                """, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("client/Program.cs", "System.Console.WriteLine(Shop.main.one());", cancellationToken).ConfigureAwait(false);
            await kit.SucceedAsync(["build", "client/client.csproj"], cancellationToken).ConfigureAwait(false);
            string clientBin = Path.Combine(kit.Folder, "client", "bin", "Debug", "net11.0");
            CheckDatabaseFiles(clientBin, "C# build");
            await kit.CheckOutputAsync(Path.Combine(clientBin, "client.dll"), "1", cancellationToken).ConfigureAwait(false);
            await kit.SucceedAsync(["publish", "client/client.csproj", "-o", "client-published"], cancellationToken).ConfigureAwait(false);
            CheckDatabaseFiles(Path.Combine(kit.Folder, "client-published"), "C# publish");

            if (database)
            {
                if (opening == "sqlite.open()")
                {
                    await kit.WriteAsync("client/Program.cs", """
                        System.Console.WriteLine(Shop.main.one());
                        var result = await Agni.Runtime.LibraryHandle.OpenLibrary("Agni.Sqlite", []);
                        System.Console.WriteLine(result.FailureMessage);
                        """, cancellationToken).ConfigureAwait(false);
                    ProcessResult packed = await kit.DotnetAsync(["publish", "client/client.csproj", "-o", "single", "-p:PublishSingleFile=true",
                        "-p:SelfContained=false", "-p:EnableSingleFileAnalyzer=false"], cancellationToken).ConfigureAwait(false);
                    bool hasNoHost = OperatingSystem.IsLinux() && packed.Output.Contains("Unable to find package Microsoft.NETCore.App.Host.", StringComparison.Ordinal);
                    if (!hasNoHost)
                    {
                        Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
                        Check.SameItems([], expected.Where(name => File.Exists(Path.Combine(kit.Folder, "single", name + ".dll"))),
                            "the .NET SDK bundled the database DLLs");
                        string executable = Path.Combine(kit.Folder, "single", OperatingSystem.IsWindows() ? "client.exe" : "client");
                        ProcessResult single = await ProcessRun.RunAsync(executable, [], kit.Folder, environment: null, cancellationToken).ConfigureAwait(false);
                        Check.Equal(0, single.ExitCode, single.Error);
                        Check.Contains("Publish without the single-file option", single.Output);
                    }

                    await kit.WriteAsync("client/Program.cs", "System.Console.WriteLine(Shop.main.one());", cancellationToken).ConfigureAwait(false);
                }

                await kit.WriteAsync("shop/main.agni", "fn main() {}\n" + new string('/', 2) + " Returns one.\npub fn one() -> Int { return 1 }\n", cancellationToken).ConfigureAwait(false);
                await kit.SucceedAsync(["build", project], cancellationToken).ConfigureAwait(false);
                await kit.SucceedAsync(["build", "client/client.csproj"], cancellationToken).ConfigureAwait(false);
                await kit.SucceedAsync(["publish", "client/client.csproj", "-o", "client-published"], cancellationToken).ConfigureAwait(false);
                foreach (string folder in new[] { Path.Combine(kit.Folder, "shop", "bin"), clientBin, Path.Combine(kit.Folder, "client-published") })
                {
                    Check.SameItems([], DatabasePackages.Where(name => File.Exists(Path.Combine(folder, name + ".dll"))), "rebuild and republish remove unused database DLLs from " + Path.GetFileName(folder));
                }
            }
        }
    }

    private static async Task ReportErrorAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        string project = await kit.ProjectAsync("fn main() {\n    print(missing)\n}\n", "", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "the Agni error fails the MSBuild project");
        CheckRelativeDiagnostic("main.agni(2,11): error AGNI", result.Output);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "shop", "bin", "shop.dll")), "no assembly was emitted");

        await kit.WriteAsync("shop/agni.toml", "kind = \"program\"\nnmae = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "the project file error fails the MSBuild project");
        CheckRelativeDiagnostic("agni.toml(2,1): error AGNI3601:", result.Output);

        await kit.WriteAsync("shop/agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        File.Delete(Path.Combine(kit.Folder, "shop", "main.agni"));
        result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "a missing entry file fails the MSBuild project");
        CheckRelativeDiagnostic("main.agni(1,1): error AGNI3619:", result.Output);
    }

    private static string RealFolder(string folder, params string[] parts)
    {
        string path = Path.Combine([folder, .. parts]);
        return OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + path : path;
    }

    private static async Task ReportProjectMistakesAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        string project = await kit.ProjectAsync("fn main() {\n    print(missing)\n}\n", "", cancellationToken).ConfigureAwait(false);
        ProcessResult failed = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(failed.ExitCode != 0, "the Agni error fails the MSBuild project");
        Check.Contains("shop.agniproj : error AGNI3619: Agni found the errors above, so shop.agniproj was not built.", failed.Output);
        Check.DoesNotContain("MSB3073", failed.Output);
        Check.DoesNotContain("Sdk.targets", failed.Output);

        File.Delete(Path.Combine(kit.Folder, "shop", "agni.toml"));
        ProcessResult noToml = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(noToml.ExitCode != 0, "a missing agni.toml fails the MSBuild project");
        Check.Contains("shop.agniproj : error AGNI3619: There is no agni.toml beside shop.agniproj.", noToml.Output);
        Check.DoesNotContain("MSB4064", noToml.Output);

        await kit.WriteAsync("shop/agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/main.agni", "fn main() { print(\"x\") }\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/shop.agniproj", """
            <Project Sdk="Agni.Sdk/1.0.0">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult target = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(target.ExitCode != 0, "a TargetFramework Agni does not use fails the MSBuild project");
        Check.Contains("error AGNI3607: shop.agniproj sets TargetFramework to net10.0, but Agni does not use it", target.Output);

        await kit.WriteAsync("shop/shop.agniproj", """
            <Project Sdk="Agni.Sdk/1.0.0">
              <PropertyGroup>
                <TargetFrameworks>net11.0;net10.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult targets = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(targets.ExitCode != 0, "TargetFrameworks fails the MSBuild project");
        Check.Contains("error AGNI3607: shop.agniproj sets TargetFrameworks to net11.0;net10.0, but Agni does not use it", targets.Output);

        await kit.WriteAsync("shop/shop.agniproj", """
            <Project Sdk="Agni.Sdk/1.0.0">
              <PropertyGroup>
                <TargetFrameworks />
              </PropertyGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", project], cancellationToken).ConfigureAwait(false);
    }

    private static void CheckRelativeDiagnostic(string expected, string output) =>
        Check.True(output.Split('\n').Any(line => line.TrimStart().StartsWith(expected, StringComparison.Ordinal)), output);

    private static async Task BuildReferenceAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        await kit.ProjectAsync("use prices\n", "kind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/agni.toml", "name = \"catalog\"\nkind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        string intent = new('/', 2);
        await kit.WriteAsync("shop/prices.agni", intent + " Prints the current price.\npub fn show() { print(\"42\") }\n"
            + "pub type Qty = Int where value > 0\npub record Line {\n    qty: Qty\n    "
            + intent + " Returns the quantity.\n    pub fn total(limit: Int) -> Int\n"
            + "        requires qty <= limit\n    { return qty }\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/consumer.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../shop/shop.agniproj" />
              </ItemGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/Program.cs", """
            Catalog.prices.show();
            long qty = args.Length > 0 && args[0] == "field" ? 0 : 3;
            long limit = args.Length > 0 && args[0] == "requires" ? 2 : 3;
            System.Console.WriteLine(Catalog.prices.Line_total(new Catalog.prices.Line(qty), limit));
            """, cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", "consumer/consumer.csproj"], cancellationToken).ConfigureAwait(false);
        string consumer = Path.Combine("consumer", "bin", "Debug", "net11.0", "consumer.dll");
        await kit.CheckOutputAsync(consumer, "42\n3", cancellationToken).ConfigureAwait(false);
        ProcessResult requires = await kit.DotnetAsync([consumer, "requires"], cancellationToken).ConfigureAwait(false);
        Check.True(requires.ExitCode is not (0 or 70), requires.Output + requires.Error);
        Check.Contains("Agni.Runtime.AgniStopException: Agni stopped this call: ", requires.Error);
        Check.Contains("requires qty <= limit of prices.Line.total", requires.Error);
        ProcessResult field = await kit.DotnetAsync([consumer, "field"], cancellationToken).ConfigureAwait(false);
        Check.True(field.ExitCode is not (0 or 70), field.Output + field.Error);
        Check.Contains("line.qty does not fit Qty", field.Error);
        Check.True(!field.Error.Split('\n')[0].Contains("$self", StringComparison.Ordinal), field.Error);

        string bin = Path.Combine(kit.Folder, "shop", "bin");
        LibraryContractRead read = LibraryAssemblies.ReadContract(Path.Combine(bin, "catalog.dll"));
        Check.True(read.IsValid, string.Join(Environment.NewLine, read.Problems));
        Check.Equal("catalog", read.Contract!.Library);
        Check.SameItems(["show", "Line.total"], read.Contract.Functions.Select(static function => function.Name), "embedded contract functions");
        Check.True(!File.Exists(Path.Combine(bin, "shop.dll")), "only the TOML-named assembly is emitted");
        await kit.SucceedAsync(["clean", "shop/shop.agniproj"], cancellationToken).ConfigureAwait(false);
        Check.SameItems([], Directory.GetFiles(bin), "cleaned library output");
    }

    private static async Task CallProgramByFileClassAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        await kit.WriteAsync("inventory/inventory.agniproj", """<Project Sdk="Agni.Sdk/1.0.0" />""", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("inventory/agni.toml", "name = \"inventory\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("inventory/main.agni", new string('/', 2) + " Returns one.\npub fn one() -> Int {\n    return 1\n}\n\nfn main() {}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("client/client.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../inventory/inventory.agniproj" />
              </ItemGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("client/Program.cs", "System.Console.WriteLine(Inventory.main.one());\n", cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", "client/client.csproj"], cancellationToken).ConfigureAwait(false);
        await kit.CheckOutputAsync(Path.Combine("client", "bin", "Debug", "net11.0", "client.dll"), "1", cancellationToken).ConfigureAwait(false);
        Check.True(File.Exists(Path.Combine(kit.Folder, "inventory", "bin", "inventory.dll")), "the project file stem still names the DLL");
    }

    private static async Task BuildLibraryWithoutMainAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        await kit.WriteAsync("invoice/invoice.agniproj", """<Project Sdk="Agni.Sdk/1.0.0" />""", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("invoice/agni.toml", "name = \"invoice\"\nkind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        string comment = new('/', 2);
        await kit.WriteAsync("invoice/invoice.agni", "use rates\n\npub type Qty = Int where value >= 1 and value <= 1000\n\n"
            + "pub record Line {\n    name: Text\n    qty: Qty\n}\n\npub choice Off {\n    Zero\n    Cut(cents: Int)\n}\n\n"
            + comment + " Prices the lines.\npub fn total(items: List<Line>, off: Off) -> Int {\n    var sum = 0\n    for item in items {\n        sum += item.qty * rates.unit()\n    }\n"
            + "    return match off {\n        Zero => sum\n        Cut(c) => sum - c\n    }\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("invoice/rates.agni", comment + " Gives the unit price.\npub fn unit() -> Int { return 10 }\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/consumer.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../invoice/invoice.agniproj" />
              </ItemGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/Program.cs", """
            using Agni.Runtime;
            using Invoice;

            var items = new AgniList<invoice.Line>(2).Add(new invoice.Line("tea", 2)).Add(new invoice.Line("mug", 3));
            System.Console.WriteLine(invoice.total(items, new invoice.Off.Cut(5)) + " " + invoice.total(items, new invoice.Off.Zero()));
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult normal = await kit.SucceedAsync(["build", "consumer/consumer.csproj", "-v:n"], cancellationToken).ConfigureAwait(false);
        Check.Contains("invoice -> " + RealFolder(kit.Folder, "invoice", "bin", "invoice.dll"), normal.Output);
        Check.Contains("Agni build \"invoice.agni\"", normal.Output);
        Check.DoesNotContain("build main.agni", normal.Output);
        Check.DoesNotContain("main.agni", normal.Output);
        await kit.CheckOutputAsync(Path.Combine("consumer", "bin", "Debug", "net11.0", "consumer.dll"), "45 50", cancellationToken).ConfigureAwait(false);
        ProcessResult detailed = await kit.SucceedAsync(["build", "invoice/invoice.agniproj", "-t:Rebuild", "-v:d"], cancellationToken).ConfigureAwait(false);
        Check.Contains("Built the library invoice from invoice.agni into ", detailed.Output);
        Check.DoesNotContain("main.agni", detailed.Output);
        string bin = Path.Combine(kit.Folder, "invoice", "bin");
        LibraryContractRead read = LibraryAssemblies.ReadContract(Path.Combine(bin, "invoice.dll"));
        Check.True(read.IsValid, string.Join(Environment.NewLine, read.Problems));
        Check.SameItems(["total", "unit"], read.Contract!.Functions.Select(static function => function.Name).Order(StringComparer.Ordinal), "the library is built from invoice.agni");
        Check.True(!File.Exists(Path.Combine(kit.Folder, "invoice", "main.agni")), "no main.agni was needed");

        await kit.WriteAsync("invoice/notes.agni", comment + " Not used.\nfn spare() -> Int { return 1 }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.DotnetAsync(["build", "invoice/invoice.agniproj"], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "two possible entry files fail the MSBuild project");
        CheckRelativeDiagnostic("agni.toml(1,1): error AGNI3619:", result.Output);
        Check.Contains("but there are 2: invoice.agni, notes.agni.", result.Output);
    }

    private static async Task ReportListFieldAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        await kit.ProjectAsync("use prices\n", "kind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/prices.agni", $$"""
            pub type Quantity = Int where value >= 1 and value <= 1000
            pub record Line {
                quantity: Quantity
            }
            {{new string('/', 2)}} Counts the lines.
            pub fn total(
                items: List<Line>
            ) -> Int
                requires items.length <= 1000
            {
                return items.length
            }
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/consumer.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../shop/shop.agniproj" />
                <Reference Include="Agni.Runtime">
                  <HintPath>../shop/bin/Agni.Runtime.dll</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("consumer/Program.cs", """
            using Agni.Runtime;
            using Shop;

            var items = new AgniList<prices.Line>(2).Add(new prices.Line(2));
            prices.total(items.Add(new prices.Line(0)));
            """, cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", "consumer/consumer.csproj"], cancellationToken).ConfigureAwait(false);

        string assembly = Path.Combine("consumer", "bin", "Debug", "net11.0", "consumer.dll");
        ProcessResult stopped = await kit.RunAsync(assembly, cancellationToken).ConfigureAwait(false);
        Check.True(stopped.ExitCode is not (0 or Agni.Runtime.ProgramStop.ExitCode), stopped.Error);
        Check.Contains("items[1].quantity does not fit Quantity where value >= 1 and value <= 1000 at ", stopped.Error);
        Check.Contains(" at prices.agni:7:5", stopped.Error);
        Check.True(!stopped.Error.Split('\n')[0].Contains(kit.Folder, StringComparison.Ordinal), "the stop names no folder of the build machine: " + stopped.Error);
    }

    private static async Task PackReleaseAsync(CancellationToken cancellationToken)
    {
        string folder = Directory.CreateTempSubdirectory("agni-release-").FullName;
        try
        {
            string configuration = string.Equals(Path.GetFileName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "release", StringComparison.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";
            foreach ((string parent, string project) in new[] { ("src", "Agni.Cli"), ("src", "Agni.Runtime"), ("src", "Agni.Sdk"), ("libraries", "Agni.Money") }
                .Concat(LibraryPackages.Select(static name => ("libraries", name))))
            {
                ProcessResult packed = await ProcessRun.RunAsync(ProcessRun.DotnetPath(),
                    ["pack", Path.Combine(parent, project, project + ".csproj"), "--no-build", "-c", configuration, "-o", folder,
                        "-nologo", "-v:q", "-m:1", "-p:UseSharedCompilation=false", "-nr:false"],
                    Repo.Root, environment: null, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
            }

            string version = typeof(Agni.Runtime.SourceLocation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
            string[] ids = ["Agni", "Agni.Runtime", "Agni.Sdk", "Agni.Money", .. LibraryPackages];
            string[] bundled = [.. LibraryPackages.SelectMany(static name => new[] { name + ".dll", name + ".Checks.dll" })
                .Order(StringComparer.Ordinal)];
            Check.SameItems(ids.Select(id => id + "." + version + ".nupkg").Order(StringComparer.Ordinal),
                Directory.GetFiles(folder, "*.nupkg").Select(Path.GetFileName).Order(StringComparer.Ordinal), "packages at the one version");
            foreach (string id in ids)
            {
                using ZipArchive package = ZipFile.OpenRead(Path.Combine(folder, id + "." + version + ".nupkg"));
                string[] entries = [.. package.Entries.Select(static e => e.FullName)];
                XDocument nuspec;
                using (Stream stream = package.GetEntry(id + ".nuspec")!.Open())
                {
                    nuspec = XDocument.Load(stream);
                }

                XElement[] all = [.. nuspec.Descendants()];
                Check.Equal(id, all.Single(static e => e.Name.LocalName == "id").Value, "package id");
                Check.Equal(version, all.Single(static e => e.Name.LocalName == "version").Value, id + " version");
                Check.Equal("Apache-2.0", all.Single(static e => e.Name.LocalName == "license").Value, id + " licence");
                Check.True(entries.Contains("README.md"), id + " carries its README");
                Check.Equal("https://github.com/isureshsubramanian/Agni", (string?)all.Single(static e => e.Name.LocalName == "repository").Attribute("url"), id + " repository");
                Check.Equal("https://github.com/isureshsubramanian/Agni", all.Single(static e => e.Name.LocalName == "projectUrl").Value, id + " project website");
                string[] outside = [.. all.Where(static e => e.Name.LocalName == "dependency")
                    .Select(static e => (string?)e.Attribute("id") ?? "")
                    .Where(d => !ids.Contains(d, StringComparer.OrdinalIgnoreCase))];
                Check.SameItems([], outside, id + " dependencies outside the release");
                Check.SameItems([], entries.Where(static file => file.Contains("Agni.Drafts", StringComparison.Ordinal)
                    || file.Contains("Agni.Days", StringComparison.Ordinal)), "no test library ships");
                string[] types = [.. all.Where(static e => e.Name.LocalName == "packageType").Select(static e => (string?)e.Attribute("name") ?? "")];
                if (id == "Agni")
                {
                    Check.SameItems(["DotnetTool"], types, "Agni is a .NET tool");
                    string settings = entries.Single(static e => e.EndsWith("/DotnetToolSettings.xml", StringComparison.Ordinal));
                    using Stream stream = package.GetEntry(settings)!.Open();
                    XElement command = XDocument.Load(stream).Descendants().Single(static e => e.Name.LocalName == "Command");
                    Check.Equal("agni", (string?)command.Attribute("Name"), "tool command name");
                    string toolFolder = settings[..(settings.LastIndexOf('/') + 1)];
                    Check.True(entries.Contains(toolFolder + "Agni.Runtime.dll"), "the tool carries the runtime library");
                    Check.SameItems(bundled.Select(file => toolFolder + "libraries/" + file),
                        entries.Where(static file => file.Contains("/libraries/", StringComparison.Ordinal)).Order(StringComparer.Ordinal), "tool libraries");
                }
                else if (id == "Agni.Sdk")
                {
                    Check.SameItems(["MSBuildSdk"], types, "Agni.Sdk is an MSBuild SDK");
                    foreach (string file in new[] { "Sdk/Sdk.props", "Sdk/Sdk.targets", "tools/agni.dll", "tools/agni.runtimeconfig.json", "tools/Agni.Runtime.dll" })
                    {
                        Check.True(entries.Contains(file), "Agni.Sdk holds " + file);
                    }
                    Check.SameItems(bundled.Select(static file => "tools/libraries/" + file),
                        entries.Where(static file => file.Contains("/libraries/", StringComparison.Ordinal)).Order(StringComparer.Ordinal), "SDK libraries");
                }
                else if (LibraryPackages.Contains(id))
                {
                    Check.True(entries.Contains("lib/net11.0/" + id + ".dll"), id + " holds its library");
                    XElement dependency = all.Single(static e => e.Name.LocalName == "dependency");
                    Check.Equal(id is "Agni.Sql" or "Agni.Redis" ? "Agni.Runtime" : "Agni.Sql", (string?)dependency.Attribute("id"));
                    Check.Equal("[" + version + "]", (string?)dependency.Attribute("version"));
                    using ZipArchive symbols = ZipFile.OpenRead(Path.Combine(folder, id + "." + version + ".snupkg"));
                    Check.True(symbols.GetEntry("lib/net11.0/" + id + ".pdb") is not null, id + " ships debug symbols");
                }
                else if (id == "Agni.Money")
                {
                    Check.True(entries.Contains("lib/net11.0/Agni.Money.dll"), "Agni.Money holds its library");
                    Check.True(!all.Any(static e => e.Name.LocalName == "dependency"), "Agni.Money stands alone");
                }
                else
                {
                    Check.True(entries.Contains("lib/net11.0/Agni.Runtime.dll"), "Agni.Runtime holds its library");
                }
            }

            string workflows = Path.Combine(Repo.Root, ".github", "workflows");
            Check.SameItems(["extensions.yml", "release.yml"], Directory.GetFiles(workflows).Select(Path.GetFileName).Order(StringComparer.Ordinal), "workflow files");
            foreach ((string name, string[] expected) in new (string, string[])[]
            {
                ("release.yml", ["  push:", "    tags: ['v*']", "  workflow_dispatch:"]),
                ("extensions.yml", ["  push:", "    tags: ['extensions-*']"]),
            })
            {
                string[] lines = File.ReadAllLines(Path.Combine(workflows, name));
                int on = Array.IndexOf(lines, "on:");
                Check.True(on >= 0, name + " has an on: block");
                string[] triggers = [.. lines.Skip(on + 1).TakeWhile(static l => l.Length == 0 || l.StartsWith(' ')).Where(static l => l.Trim().Length > 0)];
                Check.SameItems(expected, triggers, name + " starts only from its tag or by hand");
                string workflow = string.Join("\n", lines);
                Check.Contains("      id-token: write\n", workflow);
                Check.DoesNotContain("secrets.", workflow);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class SdkFixture : IDisposable
    {
        private readonly Dictionary<string, string?> environment;

        public SdkFixture()
        {
            Folder = Directory.CreateTempSubdirectory("agni-sdk-").FullName;
            Directory.CreateDirectory(Path.Combine(Folder, "feed"));
            using ZipArchive package = ZipFile.Open(Path.Combine(Folder, "feed", "Agni.Sdk.1.0.0.nupkg"), ZipArchiveMode.Create);
            using (var manifest = new StreamWriter(package.CreateEntry("Agni.Sdk.nuspec").Open()))
            {
                manifest.Write("""
                    <package>
                      <metadata>
                        <id>Agni.Sdk</id><version>1.0.0</version><authors>Agni</authors>
                        <description>Agni MSBuild project SDK</description>
                      </metadata>
                    </package>
                    """);
            }

            foreach (string file in new[] { "Sdk.props", "Sdk.targets" })
            {
                package.CreateEntryFromFile(Path.Combine(Repo.Root, "src", "Agni.Sdk", "Sdk", file), "Sdk/" + file);
            }

            File.WriteAllText(Path.Combine(Folder, "Directory.Build.props"), "<Project />");
            File.WriteAllText(Path.Combine(Folder, "Directory.Build.targets"), "<Project />");
            File.WriteAllText(Path.Combine(Folder, "NuGet.Config"), """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="local" value="feed" />
                  </packageSources>
                  <auditSources><clear /></auditSources>
                </configuration>
                """);
            environment = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["AgniCommand"] = $"\"{ProcessRun.DotnetPath()}\" \"{AgniTool.Program}\"",
                ["NUGET_PACKAGES"] = Path.Combine(Folder, "packages"),
                ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(Folder, "http-cache"),
                ["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true",
                ["MSBuildEnableWorkloadResolver"] = "false",
            };
        }

        public string Folder { get; }

        public async Task<string> ProjectAsync(string source, string settings, CancellationToken cancellationToken)
        {
            const string project = "shop/shop.agniproj";
            await WriteAsync(project, """<Project Sdk="Agni.Sdk/1.0.0" />""", cancellationToken).ConfigureAwait(false);
            await WriteAsync("shop/agni.toml", "name = \"shop\"\n" + settings, cancellationToken).ConfigureAwait(false);
            await WriteAsync("shop/main.agni", source, cancellationToken).ConfigureAwait(false);
            return project;
        }

        public Task WriteAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            string path = Path.Combine(Folder, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return File.WriteAllTextAsync(path, contents, cancellationToken);
        }

        public Task<ProcessResult> DotnetAsync(string[] arguments, CancellationToken cancellationToken)
        {
            bool explicitVerbosity = arguments.Any(static a => a.StartsWith("-v:", StringComparison.Ordinal) || a is "-v" or "--verbosity");
            string[] verbosity = explicitVerbosity ? [] : ["-v:q"];
            return ProcessRun.RunAsync(ProcessRun.DotnetPath(),
                [.. arguments, "-nologo", .. verbosity, "-m:1", "-p:UseSharedCompilation=false", "-nr:false"],
                Folder, environment, cancellationToken);
        }

        public async Task<ProcessResult> SucceedAsync(string[] arguments, CancellationToken cancellationToken)
        {
            ProcessResult result = await DotnetAsync(arguments, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Output + result.Error);
            return result;
        }

        public Task<ProcessResult> RunAsync(string assembly, CancellationToken cancellationToken) =>
            ProcessRun.RunAsync(ProcessRun.DotnetPath(), [assembly], Folder, environment, cancellationToken);

        public async Task CheckOutputAsync(string assembly, string output, CancellationToken cancellationToken)
        {
            ProcessResult result = await RunAsync(assembly, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Error);
            Check.Equal(output + "\n", result.Output.ReplaceLineEndings("\n"), "program output");
        }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
