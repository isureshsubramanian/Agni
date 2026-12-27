using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Agni.Cli;
using Agni.Emit;
using Agni.Tests.Foundation;
using Agni.Tests.Foundation.Probes;
using Agni.TestRunner;

namespace Agni.Tests.Targets;

internal static class RuntimeConfigAndPackTests
{
    private static string DotnetRoot() =>
        ProcessRun.DotnetRoot() ?? throw new CheckFailedException("could not work out the dotnet folder of this machine");

    [Test(Smoke = true)]
    private static Task Runtimeconfig_text_matches_profiles_and_runs_a_program(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("exact default JSON", Runtimeconfig_text_is_exact),
                ("synthetic profile JSON", Runtimeconfig_text_is_valid_json_with_the_profile_values),
                ("emitted program", Program_runs_with_the_profile_runtimeconfig),
                ("target from the project file", Target_is_taken_from_the_project_file),
            ],
            cancellationToken);

    private static async Task Target_is_taken_from_the_project_file(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f08-project");
        try
        {
            string source = Path.Combine(folder, "hello.agni");
            string project = Path.Combine(folder, "agni.toml");
            await File.WriteAllTextAsync(source, "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(project, "name = \"hello\"\ntarget = \"net12.0\"\n", cancellationToken).ConfigureAwait(false);
            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                int refused = await AgniCommandLine.RunAsync(["build", source], output, error, cancellationToken).ConfigureAwait(false);
                Check.Equal(2, refused, "a project file naming an unsupported target is a usage error");
                Check.Contains("AGNI3607: ", error.ToString());
                Check.Contains("agni.toml:2:10: net12.0 is not supported yet; it is added when .NET 12 is released. Agni supports net11.0.", error.ToString());
                Check.True(!Directory.Exists(Path.Combine(folder, "bin")), "nothing is built for an unsupported target");
            }

            await File.WriteAllTextAsync(project, "name = \"hello\"\ntarget = \"net11.0\"\n", cancellationToken).ConfigureAwait(false);
            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                int built = await AgniCommandLine.RunAsync(["build", source, "--msbuild"], output, error, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, built, "build with the project file target: " + error);
            }

            string config = await File.ReadAllTextAsync(Path.Combine(folder, "bin", "hello.runtimeconfig.json"), cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(config);
            Check.Equal("net11.0", document.RootElement.GetProperty("runtimeOptions").GetProperty("tfm").GetString(), "tfm from the project file");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task Runtimeconfig_text_is_exact(CancellationToken cancellationToken)
    {
        const string Expected = "{\n"
            + "  \"runtimeOptions\": {\n"
            + "    \"tfm\": \"net11.0\",\n"
            + "    \"framework\": {\n"
            + "      \"name\": \"Microsoft.NETCore.App\",\n"
            + "      \"version\": \"11.0.0\"\n"
            + "    },\n"
            + "    \"configProperties\": {\n"
            + "      \"System.Globalization.Invariant\": true\n"
            + "    }\n"
            + "  }\n"
            + "}\n";
        Check.Equal(Expected, RuntimeConfigWriter.Write(TargetProfiles.Default), "runtimeconfig.json text");
        return Task.CompletedTask;
    }

    private static Task Runtimeconfig_text_is_valid_json_with_the_profile_values(CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(RuntimeConfigWriter.Write(new TargetProfile("net12.0", 12, [])));
        JsonElement options = document.RootElement.GetProperty("runtimeOptions");
        Check.Equal("net12.0", options.GetProperty("tfm").GetString(), "tfm");
        Check.Equal("12.0.0", options.GetProperty("framework").GetProperty("version").GetString(), "version");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Reference_pack_lookup_checks_installations_and_input(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("installed pack", Reference_pack_is_found_on_this_machine),
                ("missing pack", Missing_reference_pack_gives_a_plain_message),
                ("empty root", Empty_dotnet_folder_text_gives_a_plain_message),
                ("version selection", Newest_installed_version_of_the_major_is_chosen),
            ],
            cancellationToken);

    private static async Task Reference_pack_is_found_on_this_machine(CancellationToken cancellationToken)
    {
        string root = DotnetRoot();
        Outcome<string> pack = await ReferencePack.LocateAsync(TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
        Check.True(pack.Succeeded, "the reference pack should be found under " + root + ": " + string.Join(" ", pack.Problems));
        Check.True(File.Exists(Path.Combine(pack.Value, "System.Runtime.dll")), "System.Runtime.dll in " + pack.Value);
        Check.Contains(Path.Combine("packs", "Microsoft.NETCore.App.Ref"), pack.Value);
        Check.True(pack.Value.EndsWith(Path.Combine("ref", "net11.0"), StringComparison.Ordinal), "folder ends in ref/net11.0: " + pack.Value);
    }

    private static async Task Missing_reference_pack_gives_a_plain_message(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f08-nopack");
        try
        {
            Outcome<string> pack = await ReferencePack.LocateAsync(TargetProfiles.Default, folder, cancellationToken).ConfigureAwait(false);
            Check.True(!pack.Succeeded, "nothing is installed in an empty folder");
            Check.Equal(
                "The .NET 11 reference libraries were not found under '" + folder
                + "'. Install the .NET 11 SDK; they belong in packs/Microsoft.NETCore.App.Ref/11.x/ref/net11.0.",
                pack.Problems.Single(),
                "message");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Empty_dotnet_folder_text_gives_a_plain_message(CancellationToken cancellationToken)
    {
        Outcome<string> pack = await ReferencePack.LocateAsync(TargetProfiles.Default, " ", cancellationToken).ConfigureAwait(false);
        Check.Equal("No .NET folder was given, so the net11.0 reference libraries cannot be found.", pack.Problems.Single(), "message");
    }

    private static async Task Newest_installed_version_of_the_major_is_chosen(CancellationToken cancellationToken)
    {
        string root = Repo.NewTempFolder("f08-packs");
        try
        {
            string packs = Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref");
            foreach (string version in new[] { "11.0.2", "11.0.10", "11.0.10-preview.1.5", "11.1.0-rc.1.9", "10.0.99", "12.0.0" })
            {
                Directory.CreateDirectory(Path.Combine(packs, version, "ref", version.StartsWith("12", StringComparison.Ordinal) ? "net12.0" : "net11.0"));
            }

            Outcome<string> pack = await ReferencePack.LocateAsync(TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
            Check.Equal(Path.Combine(packs, "11.1.0-rc.1.9", "ref", "net11.0"), pack.Value, "chosen folder");

            Directory.Delete(Path.Combine(packs, "11.1.0-rc.1.9"), recursive: true);
            pack = await ReferencePack.LocateAsync(TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
            Check.Equal(Path.Combine(packs, "11.0.10", "ref", "net11.0"), pack.Value, "released beats preview of the same number");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    private static async Task Cancelled_lookup_stops(CancellationToken cancellationToken)
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(false);
        try
        {
            await ReferencePack.LocateAsync(TargetProfiles.Default, DotnetRoot(), cancelled.Token).ConfigureAwait(false);
            Check.Fail("a cancelled lookup should not finish normally");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task Program_runs_with_the_profile_runtimeconfig(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f08-run");
        try
        {
            const string Name = "targets";
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(Name), typeof(object).Assembly);
            ModuleBuilder module = assembly.DefineDynamicModule(Name);
            TypeBuilder type = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            MethodBuilder main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
            ILGenerator il = main.GetILGenerator();
            il.Emit(OpCodes.Ldstr, "running on " + Environment.Version.Major);
            il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
            il.Emit(OpCodes.Ret);
            type.CreateType();
            await Emitted.SaveAsync(assembly, main, folder, Name, cancellationToken).ConfigureAwait(false);

            string config = RuntimeConfigWriter.Write(TargetProfiles.Default);
            await File.WriteAllTextAsync(Path.Combine(folder, Name + ".runtimeconfig.json"), config, cancellationToken).ConfigureAwait(false);

            ProcessResult run = await Emitted.RunAsync(folder, Name, environment: null, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
            Check.Equal("running on " + TargetProfiles.Default.Major, run.Output.Trim(), "what the program printed");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
