using System.Text.Json;
using Agni.Cli;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Web.Tests.Groundwork;

internal static class WebLibraryTests
{
    private const string AspNetBinding = """
        foreign "Microsoft.AspNetCore.WebUtilities.ReasonPhrases" {
            fn GetReasonPhrase(status: Int) -> Text
        }

        """;

    private const string ProgramSource = AspNetBinding + """
        foreign "Agni.Web.Tests.Groundwork.WebLibraryProbe" {
            async fn Check() -> Text
        }

        async fn main() {
            print(await Check())
            print(GetReasonPhrase(200))
        }

        test "starts Kestrel" {
            assert await Check() == "Kestrel answered"
        }
        """;

    [Test]
    private static Task Web_settings_are_read_and_checked(CancellationToken cancellationToken)
    {
        foreach ((string text, string? code) in new (string, string?)[]
        {
            ("", null),
            ("[web]", null),
            ("[web]\ncalls = \"https://one.example, https://two.example:8443\"\nredirects = \"\"\nother_sites = \"https://[::1]\"\n[database]\nkind = \"sqlite\"", null),
            ("[web]\nredirect = \"https://one.example\"", "AGNI3781"),
            ("[web]\ncalls = true", "AGNI3603"),
            ("[web]\ncalls = \"\"\ncalls = \"\"", "AGNI3602"),
            ("[web]\n[packages]\n[web]", "AGNI3602"),
            ("kind = \"library\"\n[web]", "AGNI3780"),
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectFileReading read = ProjectFileReader.Read("agni.toml", text);
            Check.Equal(code, read.Diagnostics.Count == 0 ? null : read.Diagnostics[0].Code, text);
            if (code is null)
            {
                Check.Equal(text.Length > 0, read.Project!.Target.IsWeb, text);
                if (text.Contains("one.example", StringComparison.Ordinal))
                {
                    Check.True(read.Project.Web!.Calls.SequenceEqual(["https://one.example", "https://two.example:8443"]), "calls");
                    Check.Equal(0, read.Project.Web.Redirects.Count, "redirects");
                    Check.Equal("https://[::1]", read.Project.Web.OtherSites.Single(), "other sites");
                    Check.True(read.Project.Database is not null, "database");
                }
            }
        }

        foreach (string invalid in new[]
        {
            "example.com", "http://example.com", "https://", "https://example.com/", "https://example.com/.",
            "https://example.com?", "https://example.com#", "https://@example.com", "https://u:p@example.com",
            "https://a.example,", ",https://a.example", "https://a.example, ,https://b.example", "https://example.com:0", "https://example.com:",
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectFileReading refused = ProjectFileReader.Read("agni.toml", $"[web]\nother_sites = \"{invalid}\"");
            Check.Equal("AGNI3782", refused.Diagnostics.Single().Code, invalid);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Only_web_builds_add_web_files_and_framework(CancellationToken cancellationToken)
    {
        string folder = MakeFolder();
        try
        {
            string root = ProcessRun.DotnetRoot()!;
            string source = Path.Combine(folder, "main.agni");
            const string Text = "fn main() {\n    print(\"hello\")\n}\n";
            await File.WriteAllTextAsync(source, Text, cancellationToken).ConfigureAwait(false);
            string baseline = Path.Combine(folder, "baseline");
            CompileResult previous = await AgniCompiler.CompileAsync(Text, source, baseline, TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
            Check.True(previous.Succeeded, string.Join(" ", previous.Problems));
            string settings = Path.Combine(folder, "agni.toml");
            await File.WriteAllTextAsync(settings, "", cancellationToken).ConfigureAwait(false);
            ProcessResult plain = await CliAsync(folder, ["build", source], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, plain.ExitCode, plain.Output + plain.Error);
            string built = Path.Combine(folder, "bin");
            string[] names = [.. Directory.GetFiles(baseline).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
            Check.SameItems([.. names.Append("main.bom.json").Order(StringComparer.Ordinal)], Directory.GetFiles(built).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal), "non-web files");
            foreach (string name in names)
            {
                byte[] original = await File.ReadAllBytesAsync(Path.Combine(baseline, name), cancellationToken).ConfigureAwait(false);
                byte[] current = await File.ReadAllBytesAsync(Path.Combine(built, name), cancellationToken).ConfigureAwait(false);
                Check.True(original.AsSpan().SequenceEqual(current), name);
            }

            await File.WriteAllTextAsync(settings, "[web]", cancellationToken).ConfigureAwait(false);
            ProcessResult web = await CliAsync(folder, ["build", source], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, web.ExitCode, web.Output + web.Error);
            Check.SameItems([.. names.Concat(["Agni.Web.dll", "main.bom.json"]).Order(StringComparer.Ordinal)], Directory.GetFiles(built).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal), "web files");
            using JsonDocument config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(built, "main.runtimeconfig.json"), cancellationToken).ConfigureAwait(false));
            Check.True(config.RootElement.GetProperty("runtimeOptions").GetProperty("frameworks").EnumerateArray()
                .Select(static framework => framework.GetProperty("name").GetString())
                .SequenceEqual(["Microsoft.NETCore.App", "Microsoft.AspNetCore.App"]), "web frameworks");

            using ReferenceCatalog catalog = (await ReferenceCatalog.OpenAsync(TargetProfiles.Default.WithWeb(), root, [], cancellationToken).ConfigureAwait(false)).Value;
            Check.True(catalog.FindType("Microsoft.AspNetCore.Builder.WebApplication").Succeeded, "ASP.NET Core reference type");

            await File.WriteAllTextAsync(source, AspNetBinding + """

                fn main() {
                    print(GetReasonPhrase(200))
                }

                test "ASP.NET Core library" {
                    assert GetReasonPhrase(200) == "OK"
                }
                """, cancellationToken).ConfigureAwait(false);
            foreach ((string command, string expected) in new[] { ("run", "OK"), ("test", "ASP.NET Core library") })
            {
                ProcessResult result = await CliAsync(folder, [command, source], cancellationToken).ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Output + result.Error);
                Check.Contains(expected, result.Output);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task A_compiled_program_starts_Kestrel(CancellationToken cancellationToken)
    {
        string folder = MakeFolder();
        try
        {
            string probe = typeof(WebLibraryProbe).Assembly.Location;
            var libraries = new PackageLibrarySet();
            libraries.Use([probe], [probe]);
            CompileResult built = await AgniCompiler.CompileAsync(ProgramSource, Path.Combine(folder, "main.agni"), Path.Combine(folder, "bin"),
                TargetProfiles.Default.WithWeb(), new CompileOptions { Libraries = libraries }, ProcessRun.DotnetRoot()!, cancellationToken).ConfigureAwait(false);
            Check.True(built.Succeeded, string.Join(" ", built.Problems) + string.Join(" ", built.Diagnostics.Select(static d => d.Message)));
            ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Path.Combine(folder, "bin", "main.dll")], folder, new Dictionary<string, string?>(), cancellationToken).ConfigureAwait(false);
            Check.Contains("Kestrel answered", result.Output + result.Error);

            libraries.UsePortableRuntime([new PackageRuntimeGroup("Native.Sample", "1.0.0", [new PackageRuntimeAsset(probe, "lib/net11.0/Native.Sample.dll", "Native.Sample.dll", "runtime", null, null)])]);
            CompileResult packaged = await AgniCompiler.CompileAsync(ProgramSource, Path.Combine(folder, "main.agni"), Path.Combine(folder, "packaged"),
                TargetProfiles.Default.WithWeb(), new CompileOptions { Libraries = libraries }, ProcessRun.DotnetRoot()!, cancellationToken).ConfigureAwait(false);
            Check.True(packaged.Succeeded, string.Join(" ", packaged.Problems));
            Check.Contains("\"Agni.Web.dll\"", await File.ReadAllTextAsync(Path.Combine(folder, "packaged", "main.deps.json"), cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Missing_web_installation_gives_install_instructions(CancellationToken cancellationToken)
    {
        string folder = MakeFolder();
        try
        {
            string packs = Directory.CreateDirectory(Path.Combine(folder, "packs")).FullName;
            string host = Path.Combine(folder, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            File.Copy(ProcessRun.DotnetPath(), host);
            var environment = new Dictionary<string, string?> { ["DOTNET_HOST_PATH"] = host };
            await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), ProgramSource, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), "[web]", cancellationToken).ConfigureAwait(false);
            ProcessResult refs = await CliAsync(folder, ["build", "main.agni"], cancellationToken, environment).ConfigureAwait(false);
            Check.True(refs.ExitCode != 0, "missing references");
            Check.Contains("ASP.NET Core 11 reference libraries", refs.Error);
            Check.Contains("Install the .NET 11 SDK", refs.Error);

            TargetProfile webProfile = TargetProfiles.Default.WithWeb();
            Outcome<IReadOnlyList<string>> installed = await WebLibraries.ReferencesAsync(webProfile, ProcessRun.DotnetRoot()!, cancellationToken).ConfigureAwait(false);
            Check.True(installed.Succeeded, string.Join(" ", installed.Problems));
            string reference = installed.Value.Single(static path => Path.GetFileName(path) == "Microsoft.AspNetCore.dll");
            string webPack = Directory.CreateDirectory(Path.Combine(packs, "Microsoft.AspNetCore.App.Ref", webProfile.FrameworkMinimumVersion, webProfile.ReferenceSubfolder)).FullName;
            File.Copy(reference, Path.Combine(webPack, "Microsoft.AspNetCore.dll"));
            foreach (string command in new[] { "run", "test" })
            {
                ProcessResult runtime = await CliAsync(folder, [command, "main.agni"], cancellationToken, environment).ConfigureAwait(false);
                Check.True(runtime.ExitCode != 0, "missing runtime for " + command);
                Check.Contains("Install the ASP.NET Core 11 Runtime", runtime.Error);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string MakeFolder()
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        return Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-library-tests", Guid.NewGuid().ToString("N"))).FullName;
    }

    private static Task<ProcessResult> CliAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var environment = overrides is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>(overrides);
        environment["TMPDIR"] = folder;
        environment["TEMP"] = folder;
        environment["TMP"] = folder;
        return ProcessRun.RunAsync(ProcessRun.DotnetPath(), [typeof(ProjectFileReader).Assembly.Location, .. arguments], folder, environment, cancellationToken);
    }
}
