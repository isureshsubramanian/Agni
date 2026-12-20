using System.Globalization;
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

    private const string Program = """
        use package "Agni.PackageFixture"

        foreign "Agni.PackageFixture.Greeter" {
            fn Greet(name: Text) -> Text
            fn Twice(n: Int) -> Int
        }

        fn main() {
            print(Greet("Ana"))
            print("{Twice(21)}")
        }

        """;

    private const string Listed = "name = \"shop\"\n\n[packages]\nAgni.PackageFixture = \"1.0.0\"\n";

    [Test]
    private static Task Packages_are_restored_locked_and_used(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("found", A_listed_package_runs_interpreted_and_built),
                ("not listed", A_used_package_must_be_listed_in_the_project_file),
                ("missing package", A_missing_package_or_library_is_reported),
                ("version conflict", Conflicting_package_versions_are_reported),
                ("lock file mismatch", A_changed_content_hash_is_refused),
            ],
            cancellationToken);

    private static async Task A_listed_package_runs_interpreted_and_built(CancellationToken cancellationToken)
    {
        using CliKit kit = await PackageKitAsync("f34-found", cancellationToken).ConfigureAwait(false);
        string nupkg = await PackAsync(kit, "Package", Fixture, "1.0.0", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", Listed, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Program, cancellationToken).ConfigureAwait(false);

        ProcessResult ran = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal(0, ran.ExitCode, "agni run " + ran.Error);
        Check.Equal("Hello, Ana!\n42\n", ran.Output, "agni run output");
        string hash = Convert.ToBase64String(SHA512.HashData(await File.ReadAllBytesAsync(nupkg, cancellationToken).ConfigureAwait(false)));
        string[] locked = [.. (await File.ReadAllLinesAsync(Path.Combine(kit.Folder, "agni.lock"), cancellationToken).ConfigureAwait(false)).Where(static l => !l.StartsWith('#'))];
        Check.SameItems([$"{Fixture} 1.0.0 sha512-{hash}"], locked, "agni.lock holds the package with the hash of its .nupkg");

        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "main.agni").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "agni build " + built.Error);
        string bin = Path.Combine(kit.Folder, "bin");
        Check.True(File.Exists(Path.Combine(bin, Fixture + ".dll")), "agni build copies the package library into bin");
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

        await File.WriteAllTextAsync(lockPath, header, cancellationToken).ConfigureAwait(false);
        ProcessResult added = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal(0, added.ExitCode, "a package missing from the lock file is added " + added.Error);
        Check.Equal(good, await File.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false), "the missing package is locked again");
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
