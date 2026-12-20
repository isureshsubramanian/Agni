using System.IO.Compression;
using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using AgniTool = Agni.Tests.Tooling.Agni;

namespace Agni.Tests.NugetBuild;

internal static class SdkBuildTests
{
    [Test]
    private static Task Dotnet_build_uses_the_Agni_SDK(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("build, run and clean a program", BuildProgramAsync),
                ("report an error at its source location", ReportErrorAsync),
                ("build and call an Agni library from C#", BuildReferenceAsync),
            ],
            cancellationToken);

    private static async Task BuildProgramAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        string project = await kit.ProjectAsync("fn main() { print(\"from Agni\") }", "", cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", project], cancellationToken).ConfigureAwait(false);
        await kit.CheckOutputAsync(Path.Combine("shop", "bin", "shop.dll"), "from Agni", cancellationToken).ConfigureAwait(false);

        string bin = Path.Combine(kit.Folder, "shop", "bin");
        string unrelated = Path.Combine(bin, "keep.txt");
        await File.WriteAllTextAsync(unrelated, "keep", cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["clean", project], cancellationToken).ConfigureAwait(false);
        Check.SameItems(["keep.txt"], Directory.GetFiles(bin).Select(Path.GetFileName), "cleaned output");
    }

    private static async Task ReportErrorAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        string project = await kit.ProjectAsync("fn main() {\n    print(missing)\n}\n", "", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "the Agni error fails the MSBuild project");
        Check.Contains(Path.Combine(kit.Folder, "shop", "main.agni") + "(2,11): error AGNI", result.Output);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "shop", "bin", "shop.dll")), "no assembly was emitted");

        await kit.WriteAsync("shop/agni.toml", "kind = \"program\"\nnmae = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "the project file error fails the MSBuild project");
        Check.Contains(Path.Combine(kit.Folder, "shop", "agni.toml") + "(2,1): error AGNI3601:", result.Output);

        await kit.WriteAsync("shop/agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        File.Delete(Path.Combine(kit.Folder, "shop", "main.agni"));
        result = await kit.DotnetAsync(["build", project], cancellationToken).ConfigureAwait(false);
        Check.True(result.ExitCode != 0, "a missing entry file fails the MSBuild project");
        Check.Contains(Path.Combine(kit.Folder, "shop", "main.agni") + "(1,1): error AGNI3619:", result.Output);
    }

    private static async Task BuildReferenceAsync(CancellationToken cancellationToken)
    {
        using var kit = new SdkFixture();
        await kit.ProjectAsync("use prices\n", "kind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/agni.toml", "name = \"catalog\"\nkind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop/prices.agni", new string('/', 2) + " Prints the current price.\npub fn show() { print(\"42\") }\n", cancellationToken).ConfigureAwait(false);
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
        await kit.WriteAsync("consumer/Program.cs", "Catalog.prices.show();\n", cancellationToken).ConfigureAwait(false);
        await kit.SucceedAsync(["build", "consumer/consumer.csproj"], cancellationToken).ConfigureAwait(false);
        await kit.CheckOutputAsync(Path.Combine("consumer", "bin", "Debug", "net11.0", "consumer.dll"), "42", cancellationToken).ConfigureAwait(false);

        string bin = Path.Combine(kit.Folder, "shop", "bin");
        LibraryContractRead read = LibraryAssemblies.ReadContract(Path.Combine(bin, "catalog.dll"));
        Check.True(read.IsValid, string.Join(Environment.NewLine, read.Problems));
        Check.Equal("catalog", read.Contract!.Library);
        Check.SameItems(["show"], read.Contract.Functions.Select(static function => function.Name), "embedded contract functions");
        Check.True(!File.Exists(Path.Combine(bin, "shop.dll")), "only the TOML-named assembly is emitted");
        await kit.SucceedAsync(["clean", "shop/shop.agniproj"], cancellationToken).ConfigureAwait(false);
        Check.SameItems([], Directory.GetFiles(bin), "cleaned library output");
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

        public Task<ProcessResult> DotnetAsync(string[] arguments, CancellationToken cancellationToken) =>
            ProcessRun.RunAsync(ProcessRun.DotnetPath(),
                [.. arguments, "-nologo", "-v:q", "-m:1", "-p:UseSharedCompilation=false", "-nr:false"],
                Folder, environment, cancellationToken);

        public async Task SucceedAsync(string[] arguments, CancellationToken cancellationToken)
        {
            ProcessResult result = await DotnetAsync(arguments, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Output + result.Error);
        }

        public async Task CheckOutputAsync(string assembly, string output, CancellationToken cancellationToken)
        {
            ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [assembly], Folder, environment, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Error);
            Check.Equal(output + "\n", result.Output.ReplaceLineEndings("\n"), "program output");
        }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
