using System.Diagnostics;
using System.Globalization;
using System.Text;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Web.Tests.PackageTrust;

internal static class PackageSafetyCommands
{
    [Test(TimeoutSeconds = 120)]
    private static async Task Redirected_add_cannot_approve_even_if_yes_is_supplied(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        const string manifest = "name = \"sample\"\n";
        string project = Path.Combine(fixture.Folder, "agni.toml");
        await File.WriteAllTextAsync(project, manifest, cancellationToken).ConfigureAwait(false);
        (int exit, string output) = await RunAsync(fixture.Folder, ["add", "Child", "--version", "1.0.0"], "yes\nPat\n", cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(2, exit, output);
        Check.Contains("requires a terminal", output);
        Check.Equal(manifest, await File.ReadAllTextAsync(project, cancellationToken).ConfigureAwait(false));
        Check.True(!File.Exists(Path.Combine(fixture.Folder, PackageSafety.ApprovalFile)), "redirected input cannot create an approval");
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "NuGet.Config"),
            """<configuration><packageSources><clear/><add key="local" value="."/></packageSources></configuration>""", cancellationToken).ConfigureAwait(false);
        foreach (StartingDriver driver in StartingPackages.Default.Drivers)
        {
            await File.WriteAllTextAsync(project, manifest, cancellationToken).ConfigureAwait(false);
            (int plainExit, string plain) = await RunAsync(fixture.Folder, ["add", driver.Name], null, cancellationToken).ConfigureAwait(false);
            Check.Equal(2, plainExit, plain);
            Check.Contains($"'{driver.Name}' {driver.Version} was not found", plain);
            await File.WriteAllTextAsync(project, manifest + $"[packages]\n{driver.Name} = \"99.0.0\"\n", cancellationToken).ConfigureAwait(false);
            (int newerExit, string newer) = await RunAsync(fixture.Folder, ["add", driver.Name], null, cancellationToken).ConfigureAwait(false);
            Check.Equal(2, newerExit, newer);
            Check.Contains($"99.0.0, which is newer than {driver.Version} on Agni's starting list", newer);
        }
    }

    [Test(TimeoutSeconds = 180)]
    private static async Task Every_command_refuses_an_unapproved_graph(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage parent = await fixture.MakeAsync("Parent", ["Child"], [], cancellationToken).ConfigureAwait(false);
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        await WriteProjectAsync(fixture, [parent, child], [fixture.Approval(parent)], cancellationToken).ConfigureAwait(false);
        string[][] commands =
        [
            ["build", "main.agni"], ["build", "used.agni", "--msbuild"], ["run", "used.agni"], ["test", "used.agni"], ["verify", "used.agni"],
            ["check", "used.agni"], ["explain", "used.agni:twice"], ["contracts", "used.agni"], ["audit", "used.agni"],
        ];
        var wrong = new List<string>();
        foreach (string[] command in commands)
        {
            (int exit, string output) = await RunAsync(fixture.Folder, command, null, cancellationToken).ConfigureAwait(false);
            if (exit != 2 || !output.Contains("not approved in agni.packages.json: Child 1.0.0. A person must review them once: run 'agni add Parent --version 1.0.0'", StringComparison.Ordinal))
            {
                wrong.Add($"{string.Join(' ', command)}: exit {exit}: {output}");
            }
        }

        Check.Equal(string.Empty, string.Join(Environment.NewLine, wrong));
        Check.True(!File.Exists(Path.Combine(fixture.Folder, PackageLock.FileName)), "refused restore cannot write the lock");
        Check.True(!File.Exists(Path.Combine(fixture.Folder, "bin", "main.dll")), "refused restore cannot emit a program");
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task Planted_build_files_never_run_even_from_an_indirect_package(CancellationToken cancellationToken)
    {
        string[] kinds = ["build/{0}.props", "build/{0}.targets", "buildTransitive/{0}.props", "buildTransitive/{0}.targets",
            "buildMultiTargeting/{0}.targets", "build/net11.0/{0}.targets", "buildTransitive/net11.0/{0}.targets",
            "tools/init.ps1", "tools/install.ps1", "tools/run.sh", "tools/run.cmd", "tools/tool.exe", "analyzers/dotnet/cs/{0}.dll",
            "contentFiles/any/any/{0}.cs", "content/{0}.txt", "sdk/Sdk.props"];
        using var fixture = new PackageSafetyFixture();
        string mark = Path.Combine(fixture.Folder, "planted-");
        fixture.Content = file => Encoding.UTF8.GetBytes(Path.GetExtension(file) switch
        {
            ".props" or ".targets" => $"""
                <Project InitialTargets="{Path.GetFileName(file).Replace('.', '_')}"><Target Name="{Path.GetFileName(file).Replace('.', '_')}" BeforeTargets="Restore;_GenerateRestoreGraph;Build">
                <Touch Files="{mark}{file.Replace('/', '-')}" AlwaysCreate="true" /></Target></Project>
                """,
            ".cs" => "static class Planted;",
            _ => $"echo planted > \"{mark}{file.Replace('/', '-')}\"",
        });
        RestoredPackage parent = await fixture.MakeAsync("Parent", ["Child"], [.. kinds.Select(static kind => string.Format(CultureInfo.InvariantCulture, kind, "Parent"))], cancellationToken).ConfigureAwait(false);
        RestoredPackage child = await fixture.MakeAsync("Child", [], [.. kinds.Select(static kind => string.Format(CultureInfo.InvariantCulture, kind, "Child"))], cancellationToken).ConfigureAwait(false);
        await WriteProjectAsync(fixture, [parent, child], [fixture.Approval(parent), fixture.Approval(child)], cancellationToken).ConfigureAwait(false);
        await PackageJson.WriteAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Folder, ".agni")).FullName, "nuget-advisories.json"),
            new AdvisorySnapshot(DateTimeOffset.UtcNow, [new PackageAdvisory("Other", "https://example.invalid/other", 0, "[1.0.0]")], []), cancellationToken).ConfigureAwait(false);
        string settings = Path.Combine(fixture.Folder, "Directory.Build.rsp");
        string hook = Path.Combine(fixture.Folder, "hook.targets");
        await File.WriteAllTextAsync(hook, $"""<Project><Target Name="Hook" BeforeTargets="Restore;_GenerateRestoreGraph"><Touch Files="{mark}settings" AlwaysCreate="true" /></Target></Project>""",
            cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(settings, $"-p:CustomAfterMicrosoftCommonTargets={hook}\n", cancellationToken).ConfigureAwait(false);
        foreach (string[] command in new[] { new[] { "build", "used.agni" }, ["build", "main.agni"], ["run", "used.agni"], ["test", "used.agni"], ["verify", "used.agni"], ["build", "used.agni"] })
        {
            (int exit, string output) = await RunAsync(fixture.Folder, command, null, cancellationToken).ConfigureAwait(false);
            Check.True(exit == 0 && !output.Contains("planted", StringComparison.OrdinalIgnoreCase), string.Join(' ', command) + ": " + output);
        }

        Check.SameItems([], Directory.EnumerateFiles(fixture.Folder, "planted-*"), "nothing planted ran in an Agni command");
        File.Delete(settings);
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "sample.agniproj"), $"""
            <Project>
              <Import Project="{Path.Combine(Root, "src", "Agni.Sdk", "Sdk", "Sdk.props")}" />
              <Import Project="{Path.Combine(Root, "src", "Agni.Sdk", "Sdk", "Sdk.targets")}" />
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        File.Delete(Path.Combine(fixture.Folder, "bin", "main.dll"));
        (int sdkExit, string sdkOutput) = await StartAsync(fixture.Folder, ["build", "sample.agniproj", "-nodeReuse:false"], null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, sdkExit, sdkOutput);
        Check.True(File.Exists(Path.Combine(fixture.Folder, "bin", "sample.dll")), sdkOutput);
        Check.SameItems([], Directory.EnumerateFiles(fixture.Folder, "planted-*"), "nothing planted ran");
        string parts = await File.ReadAllTextAsync(Path.Combine(fixture.Folder, "bin", "sample.bom.json"), cancellationToken).ConfigureAwait(false);
        Check.Contains("pkg:nuget/Child@1.0.0", parts);

        string ordinary = Directory.CreateDirectory(Path.Combine(fixture.Folder, "ordinary")).FullName;
        await File.WriteAllTextAsync(Path.Combine(ordinary, "ordinary.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
            <ItemGroup><PackageReference Include="Parent" Version="[1.0.0]" /></ItemGroup></Project>
            """, cancellationToken).ConfigureAwait(false);
        (_, string ordinaryOutput) = await StartAsync(ordinary, ["build", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-p:NuGetAudit=false"], null, cancellationToken).ConfigureAwait(false);
        Check.True(Directory.EnumerateFiles(fixture.Folder, "planted-*").Any(), "the same files do run in an ordinary .NET build: " + ordinaryOutput);
    }

    internal static string Root
    {
        get
        {
            string? folder = AppContext.BaseDirectory;
            while (folder is not null && !File.Exists(Path.Combine(folder, "Agni.slnx")))
            {
                folder = Path.GetDirectoryName(folder);
            }

            return folder ?? throw new InvalidOperationException("The repository folder was not found.");
        }
    }

    private static async Task WriteProjectAsync(PackageSafetyFixture fixture, RestoredPackage[] packages, PackageApproval[] approvals, CancellationToken cancellationToken)
    {
        string feed = Directory.CreateDirectory(Path.Combine(fixture.Folder, "feed")).FullName;
        foreach (RestoredPackage package in packages)
        {
            File.Copy(package.Archive, Path.Combine(feed, Path.GetFileName(package.Archive)));
        }

        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "NuGet.Config"),
            """<configuration><packageSources><clear/><add key="local" value="./feed"/></packageSources></configuration>""",
            cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "agni.toml"), "name = \"sample\"\n[packages]\nParent = \"1.0.0\"\n",
            cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "main.agni"), "fn main() { print(\"ready\") }\n",
            cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "used.agni"),
            "use package \"Parent\"\n\nfn twice(n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result == n + n\n{\n    return n + n\n}\n\nfn main() { print(\"ready\") }\n",
            cancellationToken).ConfigureAwait(false);
        await PackageJson.WriteAsync(Path.Combine(fixture.Folder, PackageSafety.ApprovalFile), approvals, cancellationToken).ConfigureAwait(false);
    }

    [Test(TimeoutSeconds = 90)]
    private static async Task A_package_free_program_gets_a_parts_list_and_a_library_does_not(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "main.agni"), "fn main() { print(\"ready\") }\n",
            cancellationToken).ConfigureAwait(false);
        (int exit, string output) = await RunAsync(fixture.Folder, ["build", "main.agni", "--json"], null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, exit, output);
        string parts = await File.ReadAllTextAsync(Path.Combine(fixture.Folder, "bin", "main.bom.json"), cancellationToken).ConfigureAwait(false);
        Check.Contains("\"components\": []", parts);
        Check.Contains("\"value\": \"net11.0\"", parts);
        Check.Contains(AgniCommandLine.Version, parts);
        Check.True(!Directory.Exists(Path.Combine(fixture.Folder, ".agni", "restore")), "nothing is restored without packages");
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "agni.toml"), "name = \"shapes\"\nkind = \"library\"\n", cancellationToken)
            .ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "shapes.agni"), "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 10\n{\n    return n + n\n}\n",
            cancellationToken).ConfigureAwait(false);
        (int libraryExit, string libraryOutput) = await RunAsync(fixture.Folder, ["build", "shapes.agni", "--json"], null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, libraryExit, libraryOutput);
        Check.DoesNotContain("bom", libraryOutput);
        Check.True(File.Exists(Path.Combine(fixture.Folder, "bin", "shapes.dll")), libraryOutput);
        Check.True(!File.Exists(Path.Combine(fixture.Folder, "bin", "shapes.bom.json")), "a library has no parts list of its own");
    }

    [Test(TimeoutSeconds = 90)]
    private static async Task A_build_cannot_publish_a_program_without_its_parts_list(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "main.agni"), "fn main() { print(\"ready\") }\n",
            cancellationToken).ConfigureAwait(false);
        string bin = Path.Combine(fixture.Folder, "bin");
        Directory.CreateDirectory(Path.Combine(bin, "main.bom.json"));
        (int exit, string output) = await RunAsync(fixture.Folder, ["build", "main.agni"], null, cancellationToken).ConfigureAwait(false);
        Check.True(exit != 0, output);
        Check.Contains("main.bom.json", output);
        Check.True(!File.Exists(Path.Combine(bin, "main.dll")), "a blocked parts list must prevent publication of the assembly");
    }

    private static Task<(int Exit, string Output)> RunAsync(string folder, string[] arguments, string? stdin, CancellationToken cancellationToken) =>
        StartAsync(folder, [.. Agni(), .. arguments], stdin, cancellationToken);

    private static string[] Agni()
    {
        string testAssembly = typeof(PackageSafetyCommands).Assembly.Location;
        return ["exec", "--depsfile", Path.ChangeExtension(testAssembly, ".deps.json"),
            "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"), typeof(AgniCommandLine).Assembly.Location];
    }

    private static async Task<(int Exit, string Output)> StartAsync(string folder, string[] arguments, string? stdin,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Environment["NUGET_PACKAGES"] = Path.Combine(folder, "cache");
        info.Environment["AgniCommand"] = string.Join(' ', new[] { info.FileName }.Concat(Agni()).Select(static part => "\"" + part + "\""));
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info) ?? throw new InvalidOperationException("Agni could not be started.");
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }
}
