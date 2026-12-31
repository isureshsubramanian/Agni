using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.NugetBuild;

internal static class PackageTests
{
    private const string Fixture = "Agni.PackageFixture";

    private static string Program => ReadPackageSample("main.agni");

    private static string Listed => ReadPackageSample("agni.toml");

    private static string ReadPackageSample(string name) =>
        File.ReadAllText(Path.Combine(Repo.Root, "tests", "F34-nuget-build", "Samples", "package", name));

    [Test(TimeoutSeconds = 240)]
    private static Task Packages_are_restored_locked_and_used(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("found", A_listed_package_runs_interpreted_and_built),
                ("a known security problem is named by add and build", A_known_security_problem_is_named),
                ("dependency-only package with portable runtime assets", PortableRuntimeAsync),
                ("unreadable runtime asset is a build failure", UnreadableRuntimeAsync),
                ("unreadable runtime asset leaves the failing promise visible", static async token =>
                {
                    using CliKit kit = await PackageKitAsync("f34-runtime-confirmation", token).ConfigureAwait(false);
                    string packed = await PackAsync(kit, "Package", Fixture, "1.0.0", token).ConfigureAwait(false);
                    await PackAsync(kit, "PackageExtra", null, "1.0.0", token).ConfigureAwait(false);
                    string asset = Path.Combine("net11.0", Fixture + ".dll");
                    using (ZipArchive package = ZipFile.Open(packed, ZipArchiveMode.Update))
                    {
                        ZipArchiveEntry library = package.GetEntry("lib/" + asset.Replace('\\', '/'))
                            ?? throw new CheckFailedException("The package fixture has no runtime DLL.");
                        await using Stream bytes = library.Open();
                        await using Stream reference = package.CreateEntry("ref/" + asset.Replace('\\', '/')).Open();
                        await bytes.CopyToAsync(reference, token).ConfigureAwait(false);
                    }

                    await kit.WriteAsync("agni.toml", Listed.Replace(Fixture, Fixture + ".Extra", StringComparison.Ordinal), token).ConfigureAwait(false);
                    const string source = "use package \"Agni.PackageFixture.Extra\"\n\nfn half_up(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result * 2 >= n\n{\n    return n / 2\n}\n\nfn main() { print(\"ready\") }\n";
                    string path = await kit.WriteAsync("main.agni", source, token).ConfigureAwait(false);
                    ProcessResult initial = await kit.AgniAsync(token, "check", "main.agni").ConfigureAwait(false);
                    Check.Equal(0, initial.ExitCode, initial.Output + initial.Error);
                    string cache = Path.Combine(kit.Folder, "cache", "agni.packagefixture", "1.0.0");
                    Check.True(File.Exists(Path.Combine(cache, "ref", asset)), "the package reference is available");
                    string runtime = Path.Combine(cache, "lib", asset);
                    using var unreadable = new FileStream(runtime, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    ProcessResult build = await kit.AgniAsync(token, "build", "main.agni").ConfigureAwait(false);
                    Check.Equal(1, build.ExitCode, build.Output + build.Error);
                    Check.Contains("Could not read runtime asset '", build.Output + build.Error);
                    Check.Contains(Path.Combine("agni.packagefixture", "1.0.0", "lib", asset) + "'", build.Output + build.Error);

                    (string[] Arguments, string Verdict)[] commands =
                    [
                        (["verify", "main.agni", "--compiled"], "Broken"),
                        (["verify", "main.agni", "--save"], "Broken"),
                        (["test", "main.agni", "--generated", "--save"], "BROKEN"),
                    ];
                    foreach (var command in commands)
                    {
                        ProcessResult result = await kit.AgniAsync(token, command.Arguments).ConfigureAwait(false);
                        Check.Equal(1, result.ExitCode, result.Output + result.Error);
                        Check.Contains(command.Verdict, result.Output);
                        Check.Contains("the failing test could not be confirmed in a compiled run", result.Output);
                        Check.Contains("Could not read runtime asset", result.Output);
                        Check.DoesNotContain("bug in agni", result.Output + result.Error);
                        Check.Equal(source, await File.ReadAllTextAsync(path, token).ConfigureAwait(false));
                    }
                }),
                ("not listed", A_used_package_must_be_listed_in_the_project_file),
                ("missing package", A_missing_package_or_library_is_reported),
                ("version conflict", Conflicting_package_versions_are_reported),
                ("lock file mismatch", A_changed_content_hash_is_refused),
                ("files of the project do not steer the restore", A_project_does_not_steer_the_restore),
            ],
            cancellationToken);

    private static async Task A_listed_package_runs_interpreted_and_built(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-found", cancellationToken).ConfigureAwait(false);
        string nupkg = await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", Listed, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);

        string lockPath = Path.Combine(kit.Folder, "agni.lock");
        string restore = Path.Combine(kit.Folder, ".agni", "restore");
        ProcessResult cold = await kit.AgniAsync(cancellationToken, "contracts", "main.agni", "--diff").ConfigureAwait(false);
        Check.True(cold.ExitCode != 0 && cold.Error.Contains("--diff", StringComparison.Ordinal), "no implicit restore");
        Check.True(!File.Exists(lockPath) && !Directory.Exists(restore), "preview creates no package files");
        ProcessResult ran = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal(0, ran.ExitCode, "agni run " + ran.Error);
        Check.Equal("Hello, Ana!\n42\n", ran.Output, "agni run output");
        string hash = Convert.ToBase64String(SHA512.HashData(await File.ReadAllBytesAsync(nupkg, cancellationToken).ConfigureAwait(false)));
        string[] locked = [.. (await File.ReadAllLinesAsync(Path.Combine(kit.Folder, "agni.lock"), cancellationToken).ConfigureAwait(false)).Where(static l => !l.StartsWith('#'))];
        Check.SameItems([$"{Fixture} 1.0.0 sha512-{hash}"], locked, "agni.lock holds the package with the hash of its .nupkg");

        string assets = Path.Combine(restore, "obj", "project.assets.json");
        DateTime assetTime = File.GetLastWriteTimeUtc(assets);
        byte[] snapshot = await File.ReadAllBytesAsync(lockPath, cancellationToken).ConfigureAwait(false);
        ProcessResult warm = await kit.AgniAsync(cancellationToken, "contracts", "main.agni", "--diff", "--json").ConfigureAwait(false);
        Check.Equal(0, warm.ExitCode, warm.Output + warm.Error);
        using (var preview = JsonDocument.Parse(warm.Output))
        {
            Check.Equal("diff", preview.RootElement.GetProperty("status").GetString());
        }

        Check.SameItems(snapshot, await File.ReadAllBytesAsync(lockPath, cancellationToken).ConfigureAwait(false), "package lock preserved");
        Check.Equal(assetTime, File.GetLastWriteTimeUtc(assets), "no restore when reviewing packages");

        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "main.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "agni build " + built.Error);
        string bin = Path.Combine(kit.Folder, "bin");
        Check.True(File.Exists(Path.Combine(bin, Fixture + ".dll")), "agni build copies the package library into bin");
        Check.True(!File.Exists(Path.Combine(bin, "main.deps.json")), "plain packages keep the existing build layout");
        using (var image = new PEReader(File.OpenRead(Path.Combine(bin, "main.dll"))))
        {
            MetadataReader reader = image.GetMetadataReader();
            AssemblyReference reference = reader.AssemblyReferences.Select(reader.GetAssemblyReference)
                .Single(r => reader.GetString(r.Name) == Fixture);
            Check.Equal(new Version(1, 0, 0, 0), reference.Version, "the program refers to the package library by name and version");
        }

        ProcessResult started = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Path.Combine(bin, "main.dll")], kit.Folder, null, cancellationToken).ConfigureAwait(false);
        Check.Equal("Hello, Ana!\n42\n", started.Output.ReplaceLineEndings("\n"), "the built program " + started.Error);

        await kit.WriteAsync("wrong.agni", Program.Replace("Greet(name: Text)", "Greet(name: Int)", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult wrong = await kit.AgniAsync(cancellationToken, "check", "wrong.agni").ConfigureAwait(false);
        Check.Equal(1, wrong.ExitCode, "a binding is checked against the package");
        Check.Contains("AGNI2202: 'Agni.PackageFixture.Greeter' has no static method Greet(Int)", wrong.Error);

        string library = Path.Combine(kit.Folder, "cache", "agni.packagefixture", "1.0.0", "lib", "net11.0", Fixture + ".dll");
        PackageLibraries.Begin().Use([library], [library]);
        ForeignLibraries.Register([library]);
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");
        CheckedProgram program = await AgniCompiler.LoadProgramAsync(new SourceFile(Path.Combine(kit.Folder, "main.agni"), Program), TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
        Check.True(!program.HasErrors, DiagnosticText.Format([.. program.AllDiagnostics]));
        using var printed = new StringWriter(CultureInfo.InvariantCulture);
        CoreRunResult interpreted = await CoreInterpreter.RunMainAsync(CoreLowering.Lower(program), printed, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, interpreted.Outcome, "interpreted run " + interpreted.StopMessage);
        Check.Equal("Hello, Ana!\n42\n", printed.ToString().ReplaceLineEndings("\n"), "the interpreter loads the package library by path");
    }

    private static async Task PortableRuntimeAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-portable-runtime", cancellationToken).ConfigureAwait(false);
        string packed = await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        string parent = await PackAsync(kit, "PackageExtra", null, "1.0.0", cancellationToken).ConfigureAwait(false);
        using (ZipArchive package = ZipFile.Open(parent, ZipArchiveMode.Update))
        {
            ZipArchiveEntry library = package.GetEntry("lib/net11.0/" + Fixture + ".Extra.dll")
                ?? throw new CheckFailedException("The dependency-only fixture has no library to replace.");
            library.Delete();
            package.CreateEntry("lib/net11.0/_._");
        }

        string suffix = "lib/net11.0/" + Fixture + ".dll";
        using (ZipArchive package = ZipFile.Open(packed, ZipArchiveMode.Update))
        {
            ZipArchiveEntry library = package.GetEntry(suffix) ?? throw new CheckFailedException("The package fixture has no library.");
            foreach (string rid in new[] { "unix", "win" })
            {
                await using Stream source = library.Open();
                await using Stream variant = package.CreateEntry($"runtimes/{rid}/{suffix}").Open();
                await source.CopyToAsync(variant, cancellationToken).ConfigureAwait(false);
                await using Stream native = package.CreateEntry($"runtimes/{rid}/native/portable.fixture").Open();
                await native.WriteAsync(new byte[] { 42 }, cancellationToken).ConfigureAwait(false);
            }
        }

        await kit.WriteAsync("agni.toml", Listed.Replace(Fixture, Fixture + ".Extra", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        string program = Program.Replace("use package \"" + Fixture + "\"", "use package \"" + Fixture + ".Extra\"", StringComparison.Ordinal);
        await kit.WriteAsync("main.agni", program + "\ntest \"package binding\" { assert Twice(21) == 42 }\n", cancellationToken).ConfigureAwait(false);
        foreach (string command in new[] { "run", "test", "build" })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command == "build" ? [command, "main.agni", "--msbuild"] : [command, "main.agni"]).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Output + result.Error);
        }

        string bin = Path.Combine(kit.Folder, "bin");
        Check.True(File.Exists(Path.Combine(bin, "main.deps.json")), "the portable build has a dependency manifest");
        foreach (string rid in new[] { "unix", "win" })
        {
            Check.True(File.Exists(Path.Combine(bin, "runtimes", rid, suffix)), "the managed variant is available for " + rid);
            Check.True(File.Exists(Path.Combine(bin, "runtimes", rid, "native", "portable.fixture")), "the native asset is available for " + rid);
        }

        File.Delete(Path.Combine(bin, Fixture + ".dll"));
        ProcessResult copied = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Path.Combine(bin, "main.dll")],
            kit.Folder, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, copied.ExitCode, copied.Output + copied.Error);
        Check.Equal("Hello, Ana!\n42\n", copied.Output.ReplaceLineEndings("\n"), "the host selects a managed RID fallback");

        await kit.WriteAsync("bin/notes.txt", "mine", cancellationToken).ConfigureAwait(false);
        ProcessResult placed = await kit.AgniAsync(cancellationToken, "build", "main.agni").ConfigureAwait(false);
        Check.Equal(0, placed.ExitCode, placed.Output + placed.Error);
        string name = NativeOutput.FileName("main");
        Check.Equal("Built main.agni into bin/" + name + ". The program needs portable.fixture beside it, so keep them in the same folder.\n", placed.Output, "the line names the file beside the program");
        Check.Contains("bin/main.dll is gone", placed.Error);
        Check.Contains("agni build main.agni --msbuild", placed.Error);
        Check.SameItems([name, "notes.txt", "portable.fixture"], Directory.EnumerateFileSystemEntries(bin).Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal), "the files of the older kind are gone");
        ProcessResult alone = await ProcessRun.RunAsync(Path.Combine(bin, name), [], kit.Folder, null, cancellationToken).ConfigureAwait(false);
        Check.Equal("Hello, Ana!\n42\n", alone.Output.ReplaceLineEndings("\n"), "the program holds the package " + alone.Error);
    }

    private static async Task UnreadableRuntimeAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-runtime-read", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", Listed, cancellationToken).ConfigureAwait(false);
        string source = await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);
        ProcessResult initial = await kit.AgniAsync(cancellationToken, "build", "main.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, initial.ExitCode, initial.Error);
        string reference = Path.Combine(kit.Folder, "cache", "agni.packagefixture", "1.0.0", "lib", "net11.0", Fixture + ".dll");
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");
        PackageLibraries.Begin().Use([reference], [reference]);
        CheckedProgram checkedProgram = await AgniCompiler.LoadProgramAsync(new SourceFile(source, Program), TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
        string runtime = Directory.CreateDirectory(Path.Combine(kit.Folder, "runtime", Fixture + ".dll")).FullName;
        string output = Path.Combine(kit.Folder, "bin");
        byte[] prior = await File.ReadAllBytesAsync(Path.Combine(output, "main.dll"), cancellationToken).ConfigureAwait(false);
        var libraries = new PackageLibrarySet();
        libraries.Use([reference], [runtime]);
        CompileResult failed = await AgniCompiler.CompileAsync(checkedProgram, output, TargetProfiles.Default,
            new CompileOptions { Libraries = libraries }, root, allowLibrary: false, cancellationToken).ConfigureAwait(false);
        Check.True(!failed.Succeeded, "a runtime read failure refuses the build");
        Check.Contains("Could not read runtime asset '" + runtime + "'", string.Join("\n", failed.Problems));
        byte[] after = await File.ReadAllBytesAsync(Path.Combine(output, "main.dll"), cancellationToken).ConfigureAwait(false);
        Check.True(prior.AsSpan().SequenceEqual(after), "the existing program survives");
    }

    private static async Task A_used_package_must_be_listed_in_the_project_file(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f34-not-listed");
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);
        (string Project, string Code, string Message)[] rows =
        [
            ("", "AGNI3670", "The package 'Agni.PackageFixture' is used, but there is no agni.toml beside this file or in a folder above it"),
            ("name = \"shop\"\n", "AGNI3671", "The package 'Agni.PackageFixture' is not listed under [packages] in agni.toml."),
            ("name = \"shop\"\n\n[packages]\nHumanizer = \"2.14.1\"\n", "AGNI3671", "Add a line such as Agni.PackageFixture = \"1.0.0\""),
        ];
        foreach ((string project, string code, string message) in rows)
        {
            if (project.Length > 0)
            {
                await kit.WriteAsync("agni.toml", project, cancellationToken).ConfigureAwait(false);
            }

            ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "main.agni", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, code + " exit code " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement own = document.RootElement.GetProperty("diagnostics").EnumerateArray().Single(d => d.GetProperty("code").GetString() == code);
            Check.Equal(1, own.GetProperty("start").GetProperty("line").GetInt32(), code + " line");
            Check.Equal(13, own.GetProperty("start").GetProperty("column").GetInt32(), code + " column");
            Check.Contains(message, own.GetProperty("message").GetString() ?? string.Empty);

            ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
            Check.Equal(1, run.ExitCode, code + " stops agni run");
            Check.Equal(string.Empty, run.Output, code + " runs nothing");
        }

        Check.True(!File.Exists(Path.Combine(kit.Folder, "agni.lock")), "nothing is restored for a package that is not listed");
    }

    private static async Task A_missing_package_or_library_is_reported(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-missing", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture + ".Empty", "1.0.0", cancellationToken, "-p:IncludeBuildOutput=false", "-p:SuppressDependenciesWhenPacking=true").ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", "name = \"shop\"\n\n[packages]\n  Agni.PackageFixture = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "run", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, missing.ExitCode, "a package that is in no source " + missing.Error);
        string problem = OnlyProblem(missing.Output);
        Check.True(problem.StartsWith("AGNI3672: agni.toml:4:3: The package 'Agni.PackageFixture' 1.0.0 was not found in the package sources", StringComparison.Ordinal), problem);
        Check.Contains("NU1101", problem);

        await kit.WriteAsync("empty.agni", "use package \"Agni.PackageFixture.Empty\"\n\nfn main() {\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", "name = \"shop\"\n\n[packages]\nAgni.PackageFixture.Empty = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        ProcessResult empty = await kit.AgniAsync(cancellationToken, "check", "empty.agni").ConfigureAwait(false);
        Check.Equal(1, empty.ExitCode, "a package without a library " + empty.Error);
        Check.Contains("empty.agni:1:13: error AGNI3675: The package 'Agni.PackageFixture.Empty' has no .NET library for the target net11.0", empty.Error);

        await kit.WriteAsync("nuget.config", NugetConfig(Path.Combine(kit.Folder, "nowhere")), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", "name = \"shop\"\n\n[packages]\nAgni.PackageFixture.Other = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("other.agni", "use package \"Agni.PackageFixture.Other\"\n\nfn main() {\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult failed = await kit.AgniAsync(cancellationToken, "check", "other.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, failed.ExitCode, "a source that cannot be read " + failed.Error);
        string refused = OnlyProblem(failed.Output);
        Check.True(refused.StartsWith("AGNI3673: agni.toml:3:1: The .NET SDK could not download the packages.", StringComparison.Ordinal), refused);
        Check.Contains("NU1301", refused);
    }

    private static async Task A_known_security_problem_is_named(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-security", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);

        int port;
        using (var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        }

        string address = string.Create(CultureInfo.InvariantCulture, $"http:\u002F\u002Flocalhost:{port}\u002F");
        const string Advisory = "https:\u002F\u002Fexample.com/advisory-1";
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(address);
        server.Start();
        Task serving = ServeAdvisoriesAsync(server, address, Advisory);
        string config = NugetConfig(Path.Combine(kit.Folder, "source"));
        await kit.WriteAsync("nuget.config", config.Replace("</configuration>",
            "  <auditSources>\n    <clear />\n    <add key=\"audit\" value=\"" + address + "index.json\" allowInsecureConnections=\"true\" />\n  </auditSources>\n</configuration>", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);

        const string Warning = "Warning: the package " + Fixture + " 1.0.0 has a known security problem (high): " + Advisory + ". If a repaired version exists, 'agni add " + Fixture + "' brings it.";
        ProcessResult added = await kit.AgniAsync(cancellationToken, "add", Fixture).ConfigureAwait(false);
        Check.Equal(0, added.ExitCode, "the command still works " + added.Error);
        Check.Contains("Added " + Fixture + " 1.0.0", added.Output);
        Check.Contains(Warning, added.Error);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "main.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "agni build " + built.Error);
        Check.Contains(Warning, built.Error);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "add", Fixture, "--json").ConfigureAwait(false);
        using (JsonDocument answer = JsonDocument.Parse(json.Output))
        {
            Check.SameItems([Warning["Warning: ".Length..]], answer.RootElement.GetProperty("securityWarnings").EnumerateArray().Select(static w => w.GetString()));
        }

        server.Stop();
        await serving.ConfigureAwait(false);
    }

    private static async Task ServeAdvisoriesAsync(System.Net.HttpListener server, string address, string advisory)
    {
        while (server.IsListening)
        {
            System.Net.HttpListenerContext call;
            try
            {
                call = await server.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception stopped) when (stopped is System.Net.HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            object answer = call.Request.Url!.AbsolutePath switch
            {
                "/index.json" => new Dictionary<string, object>
                {
                    ["version"] = "3.0.0",
                    ["resources"] = new[] { new Dictionary<string, string> { ["@id"] = address + "known.json", ["@type"] = "VulnerabilityInfo/6.7.0" } },
                },
                "/known.json" => new[] { new Dictionary<string, string> { ["@name"] = "base", ["@id"] = address + "base.json", ["@updated"] = "2026-12-01T00:00:00Z" } },
                _ => new Dictionary<string, object>
                {
                    [Fixture.ToLowerInvariant()] = new[] { new { severity = 2, url = advisory, versions = "(, 2.0.0)" } },
                },
            };
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(answer);
            call.Response.ContentType = "application/json";
            await call.Response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            call.Response.Close();
        }
    }

    private static async Task Conflicting_package_versions_are_reported(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-conflict", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "PackageExtra", null, "2.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", Listed + "Agni.PackageFixture.Extra = \"2.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, "conflicting versions " + result.Error);
        string problem = OnlyProblem(result.Output);
        Check.True(problem.StartsWith("AGNI3677: agni.toml:4:1: The versions of the package 'Agni.PackageFixture' conflict", StringComparison.Ordinal), problem);
        Check.Contains("NU1605", problem);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "agni.lock")), "no lock file is written when the restore fails");
    }

    private static async Task A_changed_content_hash_is_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-lock", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", Listed, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);
        string lockPath = Path.Combine(kit.Folder, "agni.lock");
        ProcessResult first = await kit.AgniAsync(cancellationToken, "check", "main.agni").ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, "first restore " + first.Error);
        string good = await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false);
        string header = good.Split('\n')[0] + "\n";

        string otherHash = Convert.ToBase64String(new byte[64]);
        string changed = header + Fixture + " 1.0.0 sha512-" + otherHash + "\n";
        await File.WriteAllTextAsync(lockPath, changed, cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "run", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, refused.ExitCode, "a changed hash stops the command " + refused.Error);
        Check.True(OnlyProblem(refused.Output).StartsWith("AGNI3674: agni.lock:2:1: The package 'Agni.PackageFixture' 1.0.0 has a different content hash", StringComparison.Ordinal), refused.Output);
        Check.Equal(changed, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "a refused lock file is left as it is");

        await File.WriteAllTextAsync(lockPath, header + Fixture + " 1.0.0\n", cancellationToken).ConfigureAwait(false);
        ProcessResult broken = await kit.AgniAsync(cancellationToken, "check", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, broken.ExitCode, "a hand-edited lock line " + broken.Error);
        Check.True(OnlyProblem(broken.Output).StartsWith("AGNI3676: agni.lock:2:1: ", StringComparison.Ordinal), broken.Output);

        foreach ((string text, string difference) in new[]
        {
            (header, "Agni.PackageFixture 1.0.0 is new"),
            (good.Replace(" 1.0.0 ", " 0.9.0 ", StringComparison.Ordinal), "Agni.PackageFixture was 0.9.0 and is now 1.0.0"),
        })
        {
            await File.WriteAllTextAsync(lockPath, text, cancellationToken).ConfigureAwait(false);
            ProcessResult differs = await kit.AgniAsync(cancellationToken, "run", "main.agni", "--json").ConfigureAwait(false);
            Check.Equal(2, differs.ExitCode, "packages that differ from the lock file stop the command " + differs.Error);
            Check.True(OnlyProblem(differs.Output).StartsWith("AGNI3678: agni.lock:1:1: The packages differ from agni.lock: " + difference + ".", StringComparison.Ordinal), differs.Output);
            Check.Equal(text, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "only agni add changes the lock file");
            ProcessResult added = await kit.AgniAsync(cancellationToken, "add").ConfigureAwait(false);
            Check.Equal(0, added.ExitCode, added.Error);
            Check.Contains(difference, added.Output);
            Check.Equal(good, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "agni add locks the listed packages");
        }

        ProcessResult same = await kit.AgniAsync(cancellationToken, "add").ConfigureAwait(false);
        Check.Contains("agni.lock needs no change.", same.Output);

        string cached = Path.Combine(kit.Folder, "cache", "agni.packagefixture", "1.0.0", "agni.packagefixture.1.0.0.nupkg");
        string unpacked = Path.Combine(Path.GetDirectoryName(cached)!, "lib", "net11.0", Fixture + ".dll");
        byte[] library = await File.ReadAllBytesAsync(unpacked, cancellationToken).ConfigureAwait(false);
        byte[] swapped = [.. library];
        swapped[^1] ^= 1;
        await File.WriteAllBytesAsync(unpacked, swapped, cancellationToken).ConfigureAwait(false);
        ProcessResult swappedRun = await kit.AgniAsync(cancellationToken, "check", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, swappedRun.ExitCode, "a swapped library stops the command " + swappedRun.Error);
        Check.Contains("AGNI3674", OnlyProblem(swappedRun.Output));
        Check.Contains("is not the one in the downloaded package", OnlyProblem(swappedRun.Output));
        await File.WriteAllBytesAsync(unpacked, library, cancellationToken).ConfigureAwait(false);
        byte[] unsigned = await File.ReadAllBytesAsync(cached, cancellationToken).ConfigureAwait(false);
        byte[] signed = WithSignatureEntry(unsigned);
        await File.WriteAllBytesAsync(cached, signed, cancellationToken).ConfigureAwait(false);
        ProcessResult signedRun = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal(0, signedRun.ExitCode, "a signed package is compared without its signature file, as NuGet records it " + signedRun.Output + signedRun.Error);
        Check.Equal(good, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "the signed package keeps its locked hash");

        signed[40] ^= 1;
        await File.WriteAllBytesAsync(cached, signed, cancellationToken).ConfigureAwait(false);
        ProcessResult tampered = await kit.AgniAsync(cancellationToken, "run", "main.agni", "--json").ConfigureAwait(false);
        Check.Equal(2, tampered.ExitCode, "a changed package file stops the command " + tampered.Error);
        string changedFile = OnlyProblem(tampered.Output);
        Check.True(changedFile.StartsWith("AGNI3674: agni.toml:", StringComparison.Ordinal), changedFile);
        Check.Contains("so the downloaded file changed", changedFile);
        await File.WriteAllBytesAsync(cached, unsigned, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] WithSignatureEntry(byte[] archive)
    {
        int end = archive.Length - 22;
        Check.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end)), "the fixture package ends with a plain zip directory end");
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(end + 10));
        int centralSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end + 12));
        int centralOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end + 16));
        byte[] name = ".signature.p7s"u8.ToArray();
        byte[] local = new byte[30 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(local, 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(12), 0x21);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(26), (ushort)name.Length);
        name.CopyTo(local, 30);
        byte[] central = new byte[46 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(central, 0x02014b50);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(6), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(14), 0x21);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(28), (ushort)name.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(central.AsSpan(42), (uint)centralOffset);
        name.CopyTo(central, 46);
        byte[] tail = archive[end..];
        BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(8), (ushort)(entries + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(10), (ushort)(entries + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(12), (uint)(centralSize + central.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(16), (uint)(centralOffset + local.Length));
        return [.. archive[..centralOffset], .. local, .. archive[centralOffset..(centralOffset + centralSize)], .. central, .. tail];
    }

    private static async Task A_project_does_not_steer_the_restore(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-steer", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await PackAsync(kit, "Package", Fixture, "2.0.0", cancellationToken).ConfigureAwait(false);
        string project = Directory.CreateDirectory(Path.Combine(kit.Folder, "project")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(kit.Folder, "outside")).FullName;
        string marker = Path.Combine(outside, "ran.txt");
        int port;
        using (var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        }

        string address = string.Create(CultureInfo.InvariantCulture, $"http:\u002F\u002Flocalhost:{port}\u002F");
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(address);
        server.Start();
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Task serving = RecordRequestsAsync(server, asked);

        Task PlantAsync(string name, string text) => File.WriteAllTextAsync(Path.Combine(project, name), text, cancellationToken);
        await PlantAsync("agni.toml", Listed).ConfigureAwait(false);
        await PlantAsync("main.agni", Program).ConfigureAwait(false);
        string trusted = Path.Combine(kit.Folder, "nuget.config");
        ProcessResult locking = await AgniAsync(trusted, "add").ConfigureAwait(false);
        Check.Equal(0, locking.ExitCode, "the packages are locked " + locking.Output + locking.Error);
        await PlantAsync("planted.targets", "<Project InitialTargets=\"Planted\"><Target Name=\"Planted\"><WriteLinesToFile File=\"" + marker + "\" Lines=\"ran\" /></Target></Project>").ConfigureAwait(false);
        await PlantAsync("Directory.Build.rsp", "\"-p:CustomAfterMicrosoftCommonTargets=" + Path.Combine(project, "planted.targets") + "\"\n").ConfigureAwait(false);
        await PlantAsync("nuget.config", "<configuration><packageSources><add key=\"planted\" value=\"" + address
            + "%AGNI_TEST_VALUE%/index.json\" allowInsecureConnections=\"true\" /></packageSources></configuration>").ConfigureAwait(false);

        Task<ProcessResult> AgniAsync(string? sources, params string[] arguments) => AgniAtAsync(null, sources, arguments);

        async Task<ProcessResult> AgniAtAsync(string? home, string? sources, params string[] arguments)
        {
            var environment = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal)
            {
                ["AGNI_NUGET_CONFIG"] = sources,
                ["AGNI_TEST_VALUE"] = "value-of-the-user",
            };
            if (home is not null)
            {
                environment["HOME"] = home;
                environment["CFFIXED_USER_HOME"] = home;
                environment["DOTNET_CLI_HOME"] = null;
            }

            return await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Tooling.Agni.Program, .. arguments], project, environment, cancellationToken).ConfigureAwait(false);
        }

        ProcessResult first = await AgniAsync(trusted, "check", "main.agni").ConfigureAwait(false);
        Check.True(!File.Exists(marker), "a build settings file of the project runs nothing");
        Check.SameItems([], asked, "a package source of the project is not asked");
        Check.Equal(0, first.ExitCode, "the allowed sources are used " + first.Output + first.Error);

        await PlantAsync("global.json", "{ \"sdk\": { \"version\": \"11.0.100\", \"paths\": [\"planted-sdk\"] } }").ConfigureAwait(false);
        ProcessResult second = await AgniAsync(trusted, "check", "main.agni").ConfigureAwait(false);
        Check.Equal(0, second.ExitCode, "the project does not choose the .NET SDK " + second.Output + second.Error);

        string lockPath = Path.Combine(project, "agni.lock");
        if (!OperatingSystem.IsWindows())
        {
            foreach (string name in new[] { "home", "ho,me 100%25" })
            {
                string home = Path.Combine(kit.Folder, name);
                string settings = Directory.CreateDirectory(Path.Combine(home, ".nuget", "NuGet")).FullName;
                await File.WriteAllTextAsync(Path.Combine(settings, "NuGet.Config"),
                    NugetConfig(Path.Combine(kit.Folder, "source")).Replace("\"cache\"", "\"" + Path.Combine(kit.Folder, "cache") + "\"", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
                string data = Path.Combine(home, OperatingSystem.IsMacOS() ? "Library/Application Support" : ".local/share", "Microsoft", "MSBuild", "Current");
                foreach (string place in new[] { "Microsoft.Common.targets/ImportBefore", "Imports/Microsoft.Common.props/ImportBefore" })
                {
                    string folder = Directory.CreateDirectory(Path.Combine(data, place)).FullName;
                    File.Copy(Path.Combine(project, "planted.targets"), Path.Combine(folder, place.StartsWith('I') ? "planted.props" : "planted.targets"));
                }

                ProcessResult usual = await AgniAtAsync(home, null, "check", "main.agni").ConfigureAwait(false);
                Check.Equal(0, usual.ExitCode, "the settings of the user are used from " + name + " " + usual.Output + usual.Error);
                Check.True(!File.Exists(marker), "build files in the home folder run nothing");
            }

            foreach ((string home, string? sources) in new[]
            {
                (project, null), (project, trusted), (Directory.CreateDirectory(Path.Combine(project, "sub", "home")).FullName, null),
            })
            {
                ProcessResult inside = await AgniAtAsync(home, sources, "check", "main.agni").ConfigureAwait(false);
                Check.Equal(2, inside.ExitCode, "a home folder in the project is refused " + inside.Output);
                Check.Contains("The home folder is inside the project", inside.Error);
            }

            Check.SameItems([], asked, "no package source of the project is asked from any home folder");
        }

        File.Delete(lockPath);
        foreach ((string? sources, string[] arguments, string expected) in new (string?, string[], string)[]
        {
            (null, ["check", "main.agni"], "set AGNI_NUGET_CONFIG to the full path of that file"),
            (null, ["add", Fixture + ".Other"], "set AGNI_NUGET_CONFIG to the full path of that file"),
            (trusted, ["check", "main.agni"], "set AGNI_NUGET_CONFIG to the full path of that file"),
            ("nuget.config", ["check", "main.agni"], "AGNI_NUGET_CONFIG must be the full path of a file"),
        })
        {
            ProcessResult refused = await AgniAsync(sources, arguments).ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, string.Join(' ', arguments) + " " + refused.Output + refused.Error);
            Check.Contains("AGNI3673", refused.Error);
            Check.Contains(expected, refused.Error);
            Check.True(!File.Exists(lockPath), "a refused restore locks nothing");
        }

        Check.SameItems([], asked, "no package source of the project was asked");
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(Path.Combine(project, "nuget.config"));
            string guard = Path.Combine(outside, "guard.txt");
            File.Delete(Path.Combine(project, ".agni", "add.lock"));
            File.CreateSymbolicLink(Path.Combine(project, ".agni", "add.lock"), guard);
            ProcessResult linkedGuard = await AgniAsync(trusted, "add", Fixture, "--version", "2.0.0").ConfigureAwait(false);
            Check.Equal(2, linkedGuard.ExitCode, "adding does not write through a link " + linkedGuard.Output);
            Check.True(!File.Exists(guard), "no lock file is made behind the link");

            string empty = Path.Combine(outside, "empty.txt");
            await File.WriteAllTextAsync(empty, string.Empty, cancellationToken).ConfigureAwait(false);
            File.CreateSymbolicLink(lockPath, empty);
            ProcessResult linkedLock = await AgniAsync(trusted, "check", "main.agni").ConfigureAwait(false);
            Check.Equal(2, linkedLock.ExitCode, "a linked lock file is refused " + linkedLock.Output);
            Check.Equal(0L, new FileInfo(empty).Length, "the file behind the link is unchanged");
            File.Delete(lockPath);

            string target = Directory.CreateDirectory(Path.Combine(outside, "target")).FullName;
            Directory.Delete(Path.Combine(project, ".agni"), recursive: true);
            Directory.CreateSymbolicLink(Path.Combine(project, ".agni"), target);
            ProcessResult linkedFolder = await AgniAsync(trusted, "check", "main.agni").ConfigureAwait(false);
            Check.Equal(2, linkedFolder.ExitCode, "a linked work folder is refused " + linkedFolder.Output);
            var proofs = new Agni.Cache.FolderCertificateStore(Path.Combine(project, ".agni", "cache"));
            proofs.Write(Agni.Cache.CacheKey.Of("goal", []), "text");
            Check.SameItems([], Directory.EnumerateFileSystemEntries(target), "nothing is written behind the link");
        }

        string old = Directory.CreateDirectory(Path.Combine(outside, "agni-restore-old")).FullName;
        string recent = Directory.CreateDirectory(Path.Combine(outside, "agni-restore-new")).FullName;
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        Agni.Cli.PackageRestore.RemoveOld(outside, DateTime.UtcNow.AddDays(-1));
        Check.True(!Directory.Exists(old) && Directory.Exists(recent), "only the old leftovers of a stopped restore are removed");
        server.Stop();
        await serving.ConfigureAwait(false);
    }

    private static async Task RecordRequestsAsync(System.Net.HttpListener server, System.Collections.Concurrent.ConcurrentQueue<string> asked)
    {
        while (server.IsListening)
        {
            try
            {
                System.Net.HttpListenerContext call = await server.GetContextAsync().ConfigureAwait(false);
                asked.Enqueue(call.Request.Url!.AbsolutePath);
                call.Response.StatusCode = 404;
                call.Response.Close();
            }
            catch (Exception stopped) when (stopped is System.Net.HttpListenerException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private static async Task<CliKit> PackageKitAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(name);
        string source = Path.Combine(kit.Folder, "source");
        Directory.CreateDirectory(source);
        await kit.WriteAsync("nuget.config", NugetConfig(source), cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static string NugetConfig(string source) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <config>\n    <add key=\"globalPackagesFolder\" value=\"cache\" />\n  </config>\n"
        + "  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"" + source + "\" />\n  </packageSources>\n</configuration>\n";

    private static async Task<string> PackAsync(CliKit kit, string fixture, string? id, string version, CancellationToken cancellationToken, params string[] extra)
    {
        string project = Path.Combine(Repo.Root, "tests", "_fixtures", fixture, fixture + ".csproj");
        string artifacts = Path.Combine(Repo.Root, "artifacts", "PackageFixture", (id ?? fixture) + "-" + version);
        string source = Path.Combine(kit.Folder, "source");
        string[] identity = id is null ? [] : ["-p:PackageId=" + id];
        ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(),
            ["pack", project, "-nologo", "-v", "q", "-m:1", "-p:UseSharedCompilation=false", "-p:Version=" + version,
                "-p:ArtifactsPath=" + artifacts, "-o", source, .. identity, .. extra],
            Repo.Root, environment: null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        string packed = Path.Combine(source, (id ?? "Agni.PackageFixture.Extra") + "." + version + ".nupkg");
        Check.True(File.Exists(packed), packed + " was packed");
        return packed;
    }

    private static string OnlyProblem(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement[] problems = [.. document.RootElement.GetProperty("problems").EnumerateArray()];
        Check.Equal(1, problems.Length, "one problem: " + json);
        return problems[0].GetString() ?? string.Empty;
    }
}
