using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Foundation;

namespace Agni.Tests.Targets;

internal static class EveryVersionTests
{
    private static readonly string[] OwnSamples = ["decimals", "division_stop", "exit_and_error", "overflow_stop", "text_values"];

    private static string SamplesFolder => Path.Combine(Repo.Root, "tests", "F08-targets", "Samples");

    private static string DotnetRoot() =>
        ProcessRun.DotnetRoot() ?? throw new CheckFailedException("could not work out the dotnet folder of this machine");

    private static string Recorded(string folder, string name, string extension)
    {
        string path = Path.Combine(folder, name + extension);
        return File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : string.Empty;
    }

    private static int RecordedExit(string folder, string name)
    {
        string text = Recorded(folder, name, ".exit").Trim();
        return text.Length == 0 ? 0 : int.Parse(text, CultureInfo.InvariantCulture);
    }

    private static async Task<(ProgramFiles Files, ProcessResult Run)> CompileAndRunAsync(
        string folder, string name, TargetProfile profile, string output, CancellationToken cancellationToken)
    {
        string fileName = name + ".agni";
        string source = await File.ReadAllTextAsync(Path.Combine(folder, fileName), cancellationToken).ConfigureAwait(false);
        CompileResult compiled = await AgniCompiler
            .CompileAsync(source, fileName, output, profile, DotnetRoot(), cancellationToken)
            .ConfigureAwait(false);
        Check.True(
            compiled.Succeeded,
            profile.Moniker + ": " + fileName + " should compile. " + string.Join(" ", compiled.Problems)
            + string.Join(" ", compiled.Diagnostics.Select(d => d.Message)));
        ProgramFiles files = compiled.Files!;
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], output, environment: null, cancellationToken)
            .ConfigureAwait(false);
        return (files, new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n")));
    }

    private static async Task CheckFolderAsync(string folder, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            foreach (string name in names)
            {
                string output = Repo.NewTempFolder("f08-" + profile.Moniker + "-" + name);
                try
                {
                    (ProgramFiles _, ProcessResult run) = await CompileAndRunAsync(folder, name, profile, output, cancellationToken).ConfigureAwait(false);
                    string label = profile.Moniker + " " + name + ".agni";
                    Check.Equal(Recorded(folder, name, ".out"), run.Output, label + ": printed output");
                    Check.Equal(Recorded(folder, name, ".err"), run.Error, label + ": error output");
                    Check.Equal(RecordedExit(folder, name), run.ExitCode, label + ": exit code");
                }
                finally
                {
                    Directory.Delete(output, recursive: true);
                }
            }
        }
    }

    [Test(Smoke = true)]
    private static Task The_profile_list_is_not_empty_and_starts_with_the_default(CancellationToken cancellationToken)
    {
        Check.True(TargetProfiles.All.Count > 0, "at least one supported version");
        Check.Equal(TargetProfiles.All[0], TargetProfiles.Default, "default profile is the first one");
        Check.Equal(TargetProfiles.All.Count, TargetProfiles.All.Select(p => p.Moniker).Distinct(StringComparer.Ordinal).Count(), "monikers are distinct");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Every_profile_can_be_chosen_by_its_own_name(CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            Outcome<TargetProfile> chosen = TargetChoice.Choose(profile.Moniker);
            Check.True(chosen.Succeeded, profile.Moniker + " should be accepted");
            Check.Equal(profile, chosen.Value, profile.Moniker + " gives its own profile");
        }

        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Every_profile_runs_the_kit_examples_and_target_samples(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("kit examples", Kit_examples_behave_the_same_on_every_version),
                ("target samples", Own_samples_behave_the_same_on_every_version),
            ],
            cancellationToken);

    private static Task Kit_examples_behave_the_same_on_every_version(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(KitFiles.SkillFolder, "examples");
        IReadOnlyList<Example> examples = KitFiles.Examples();
        Check.True(examples.Count >= 10, "the kit has its examples; found " + examples.Count.ToString(CultureInfo.InvariantCulture));
        return CheckFolderAsync(folder, examples.Select(e => e.Name), cancellationToken);
    }

    private static Task Own_samples_behave_the_same_on_every_version(CancellationToken cancellationToken)
    {
        Check.SameItems(
            OwnSamples,
            Directory.EnumerateFiles(SamplesFolder, "*.agni").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal),
            "samples in tests/F08-targets/Samples");
        return CheckFolderAsync(SamplesFolder, OwnSamples, cancellationToken);
    }

    [Test]
    private static async Task Run_time_stops_give_70_and_one_plain_line_on_every_version(CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            foreach (string name in new[] { "overflow_stop", "division_stop" })
            {
                string output = Repo.NewTempFolder("f08-stop-" + name);
                try
                {
                    (ProgramFiles _, ProcessResult run) = await CompileAndRunAsync(SamplesFolder, name, profile, output, cancellationToken).ConfigureAwait(false);
                    Check.Equal(70, run.ExitCode, profile.Moniker + " " + name + ": exit code");
                    Check.True(run.Error.StartsWith("Agni stopped the program: ", StringComparison.Ordinal), "stop message: " + run.Error);
                    Check.Equal(1, run.Error.TrimEnd('\n').Split('\n').Length, profile.Moniker + " " + name + ": one line on the error output");
                }
                finally
                {
                    Directory.Delete(output, recursive: true);
                }
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Emitted_artifacts_identify_the_target_profile(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("runtime configuration", Runtimeconfig_names_the_profile_framework_version),
                ("debug file and reference metadata", Debug_file_is_present_and_the_program_points_at_the_profile_libraries),
            ],
            cancellationToken);

    private static async Task Runtimeconfig_names_the_profile_framework_version(CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            string output = Repo.NewTempFolder("f08-config");
            try
            {
                (ProgramFiles files, ProcessResult _) = await CompileAndRunAsync(SamplesFolder, "decimals", profile, output, cancellationToken).ConfigureAwait(false);
                string text = await File.ReadAllTextAsync(files.RuntimeConfigPath, cancellationToken).ConfigureAwait(false);
                Check.Equal(RuntimeConfigWriter.Write(profile), text.ReplaceLineEndings("\n"), profile.Moniker + ": runtimeconfig text");
                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement options = document.RootElement.GetProperty("runtimeOptions");
                Check.Equal(profile.Moniker, options.GetProperty("tfm").GetString(), "tfm");
                JsonElement framework = options.GetProperty("framework");
                Check.Equal("Microsoft.NETCore.App", framework.GetProperty("name").GetString(), "framework name");
                Check.Equal(profile.Major.ToString(CultureInfo.InvariantCulture) + ".0.0", framework.GetProperty("version").GetString(), "framework version");
                Check.True(
                    Path.GetFileName(files.RuntimeConfigPath).EndsWith(".runtimeconfig.json", StringComparison.Ordinal),
                    "runtimeconfig file name: " + files.RuntimeConfigPath);
            }
            finally
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    private static async Task Debug_file_is_present_and_the_program_points_at_the_profile_libraries(CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            string output = Repo.NewTempFolder("f08-debug");
            try
            {
                (ProgramFiles files, ProcessResult _) = await CompileAndRunAsync(SamplesFolder, "decimals", profile, output, cancellationToken).ConfigureAwait(false);
                Check.True(File.Exists(files.PdbPath), profile.Moniker + ": debug file exists at " + files.PdbPath);
                Check.Equal(Path.GetFileNameWithoutExtension(files.ProgramPath), Path.GetFileNameWithoutExtension(files.PdbPath), "debug file is named like the program");
                Check.Equal(Path.GetDirectoryName(files.ProgramPath), Path.GetDirectoryName(files.PdbPath), "debug file sits beside the program");

                byte[] pdb = await File.ReadAllBytesAsync(files.PdbPath, cancellationToken).ConfigureAwait(false);
                Check.True(pdb.Length > 4 && pdb[0] == (byte)'B' && pdb[1] == (byte)'S' && pdb[2] == (byte)'J' && pdb[3] == (byte)'B', "the debug file is a portable debug file");

                using var stream = File.OpenRead(files.ProgramPath);
                using var reader = new PEReader(stream);
                MetadataReader metadata = reader.GetMetadataReader();
                bool found = false;
                foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
                {
                    AssemblyReference reference = metadata.GetAssemblyReference(handle);
                    if (metadata.GetString(reference.Name) == "System.Runtime")
                    {
                        found = true;
                        Check.Equal(profile.Major, reference.Version.Major, profile.Moniker + ": System.Runtime major version the program points at");
                    }
                }

                Check.True(found, profile.Moniker + ": the program refers to System.Runtime");
                bool pdbEntry = reader.ReadDebugDirectory().Any(e => e.Type == DebugDirectoryEntryType.CodeView);
                Check.True(pdbEntry, profile.Moniker + ": the program names its debug file");
            }
            finally
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Test]
    private static async Task Reference_libraries_are_found_for_every_profile(CancellationToken cancellationToken)
    {
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            Outcome<string> pack = await ReferencePack.LocateAsync(profile, DotnetRoot(), cancellationToken).ConfigureAwait(false);
            Check.True(pack.Succeeded, profile.Moniker + ": " + string.Join(" ", pack.Problems));
            Check.True(pack.Value.EndsWith(profile.ReferenceSubfolder, StringComparison.Ordinal), "folder ends in " + profile.ReferenceSubfolder);
        }
    }

    [Test]
    private static Task Unknown_targets_are_rejected_in_plain_words_for_every_profile(CancellationToken cancellationToken)
    {
        int newest = TargetProfiles.All.Max(p => p.Major);
        string next = "net" + (newest + 1).ToString(CultureInfo.InvariantCulture) + ".0";
        Outcome<TargetProfile> tooNew = TargetChoice.Choose(next);
        Check.True(!tooNew.Succeeded, next + " is not supported yet");
        Check.Equal(next + " is not supported yet; it is added when .NET " + (newest + 1).ToString(CultureInfo.InvariantCulture) + " is released.", tooNew.Problems.Single(), "message");

        int oldest = TargetProfiles.All.Min(p => p.Major);
        string old = "net" + (oldest - 1).ToString(CultureInfo.InvariantCulture) + ".0";
        Outcome<TargetProfile> tooOld = TargetChoice.Choose(old);
        Check.True(!tooOld.Succeeded, old + " is older than the minimum");
        Check.Contains("is older than the minimum .NET " + oldest.ToString(CultureInfo.InvariantCulture), tooOld.Problems.Single());
        return Task.CompletedTask;
    }

    [Test]
    private static Task Feature_newer_than_the_target_names_the_version_needed_for_every_profile(CancellationToken cancellationToken)
    {
        TargetProfile future = new("net" + (TargetProfiles.All.Max(p => p.Major) + 1).ToString(CultureInfo.InvariantCulture) + ".0", TargetProfiles.All.Max(p => p.Major) + 1, [Capabilities.RuntimeAsync, "future-thing"]);
        IReadOnlyList<TargetProfile> supported = [.. TargetProfiles.All, future];
        foreach (TargetProfile profile in TargetProfiles.All)
        {
            IReadOnlyList<string> problems = TargetChoice.CheckCapability("future-thing", profile, supported);
            Check.Equal(1, problems.Count, profile.Moniker + ": number of problems");
            Check.Equal(
                "'future-thing' needs " + future.Moniker + " or newer, but the target is " + profile.Moniker + ". Set the target to " + future.Moniker + " or newer.",
                problems[0],
                profile.Moniker + ": message");
            Check.Equal(0, TargetChoice.CheckCapability("future-thing", future, supported).Count, "the newer target has it");
        }

        return Task.CompletedTask;
    }
}
