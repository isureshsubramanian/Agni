using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Tooling;

internal static class CliCheckBuildTests
{
    [Test(Smoke = true, TimeoutSeconds = 180)]
    private static Task Check_and_build_command_invocations(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check and build single files", Check_and_build_single_files),
                ("check and build command forms", Check_and_build_command_forms),
            ],
            cancellationToken);

    private static Task Check_and_build_single_files(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Check results", Check_reports_success_and_diagnostics),
                ("Build results", Build_writes_outputs_only_for_a_valid_program),
                ("Library status", Owner184LibraryTests.Check_reports_library_status_and_diagnostics),
                ("Invalid main declarations", Owner184LibraryTests.D183_two_mains_and_a_wrong_main_stay_errors_in_check),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Check_reports_success_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string Sample, string[] Args, int ExitCode, Func<ProcessResult, string>? DescribeExit, Action<CliKit, ProcessResult> CheckOutput)[] rows =
        [
            ("check of a good file exits 0", "check-ok", "cli-hello.agni", ["check", "cli-hello.agni"], 0, null, static (kit, result) =>
            {
                Check.Equal("cli-hello.agni: no errors.\n", result.Output, "standard output");
                Check.Equal(string.Empty, result.Error, "standard error");
                Check.SameItems(["cli-hello.agni"], kit.FileNames(), "check writes nothing");
            }),
            ("check of a file with errors exits 1 and shows the diagnostic", "check-errors", "cli-type-error.agni", ["check", "cli-type-error.agni"], 1, null, static (_, result) =>
            {
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("cli-type-error.agni:4:22: error AGNI2005: 'count' is declared as Int, but this is Text.", result.Error);
                Check.Contains("    let count: Int = \"three\"", result.Error);
                Check.Contains("cli-type-error.agni: 1 error.\n", result.Error);
            }),
            ("check with errors in json uses the diagnostic format", "check-json", "cli-type-error.agni", ["check", "cli-type-error.agni", "--json"], 1, null, static (_, result) =>
            {
                Check.Equal(string.Empty, result.Error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                JsonElement root = doc.RootElement;
                Check.Equal("check", root.GetProperty("command").GetString(), "command");
                Check.True(!root.GetProperty("ok").GetBoolean(), "ok is false");
                Check.Equal("errors", root.GetProperty("status").GetString(), "status");
                Check.Equal(1, root.GetProperty("exitCode").GetInt32(), "exitCode");
                Check.Equal(1, root.GetProperty("formatVersion").GetInt32(), "formatVersion");
                JsonElement diagnostics = root.GetProperty("diagnostics");
                Check.Equal(1, diagnostics.GetArrayLength(), "diagnostic count");
                Check.Equal("AGNI2005", diagnostics[0].GetProperty("code").GetString(), "code");
                Check.Equal("error", diagnostics[0].GetProperty("severity").GetString(), "severity");
                Check.Equal(4, diagnostics[0].GetProperty("start").GetProperty("line").GetInt32(), "line");
                Check.Equal(22, diagnostics[0].GetProperty("start").GetProperty("column").GetInt32(), "column");
            }),
            ("check of a good file in json", "check-json-ok", "cli-hello.agni", ["--json", "check", "cli-hello.agni"], 0, null, static (_, result) =>
            {
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                Check.True(doc.RootElement.GetProperty("ok").GetBoolean(), "ok");
                Check.Equal("checked", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(0, doc.RootElement.GetProperty("diagnostics").GetArrayLength(), "no diagnostics");
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.CopySampleAsync(row.Sample, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, result.ExitCode, row.DescribeExit?.Invoke(result) ?? "exit code");
                row.CheckOutput(kit, result);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Build_writes_outputs_only_for_a_valid_program(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("paths typed with the platform separator are shown with forward slashes", static async cancellationToken =>
            {
                Check.Equal(OperatingSystem.IsWindows() ? "sub/app.agni" : "sub\\app.agni", ShownPaths.Slashes("sub\\app.agni"), "a backslash is a separator only on Windows");
                using CliKit kit = CliKit.Open("build-sub");
                Directory.CreateDirectory(Path.Combine(kit.Folder, "sub"));
                await kit.WriteAsync(Path.Combine("sub", "shop.agni"), new string('/', 2) + " Gives the price.\npub fn price() -> Int {\n    return 4\n}\n", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync(Path.Combine("sub", "app.agni"), "use shop\n\nfn main() {\n    print(\"{shop.price()}\")\n}\n", cancellationToken).ConfigureAwait(false);
                string typed = Path.Combine("sub", "app.agni");
                ProcessResult built = await kit.AgniAsync(cancellationToken, "build", typed).ConfigureAwait(false);
                Check.Equal(0, built.ExitCode, "exit code: " + built.Error);
                Check.Equal("Built sub/app.agni into sub/bin/" + global::Agni.Emit.NativeOutput.FileName("app") + ".\n", built.Output, "standard output");
                await kit.WriteAsync(Path.Combine("sub", "shop.agni"), new string('/', 2) + " Gives the price.\npub fn price() -> Int {\n    return true\n}\n", cancellationToken).ConfigureAwait(false);
                ProcessResult broken = await kit.AgniAsync(cancellationToken, "check", typed).ConfigureAwait(false);
                Check.Equal(1, broken.ExitCode, "exit code of a broken imported module");
                string[] lines = (broken.Error + "\n" + broken.Output).Split('\n');
                Check.True(lines.Any(static line => line.StartsWith("shop.agni:3:12: error AGNI2005", StringComparison.Ordinal)), broken.Error);
                Check.True(lines.Contains("app.agni: 1 error.", StringComparer.Ordinal), broken.Error + broken.Output);
                Check.DoesNotContain(kit.Folder, broken.Error + broken.Output);
                Check.DoesNotContain("\\", broken.Error + broken.Output);
                ProcessResult json = await kit.AgniAsync(cancellationToken, "check", typed, "--json").ConfigureAwait(false);
                Check.Contains("\"shop.agni\"", json.Output);
                Check.DoesNotContain(kit.Folder, json.Output);
                Check.DoesNotContain("\\\\shop.agni", json.Output);
                ProcessResult msbuild = await kit.AgniAsync(cancellationToken, "build", typed, "--msbuild").ConfigureAwait(false);
                Check.Contains("sub/shop.agni(3,", msbuild.Error);
                Check.DoesNotContain(kit.Folder, msbuild.Error);
            }),
            ("build writes one program that runs alone, replaces only its own files and gives the same bytes again", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-ok");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string name = global::Agni.Emit.NativeOutput.FileName("cli-hello");
                string bin = Path.Combine(kit.Folder, "bin");
                Directory.CreateDirectory(bin);
                string mine = await kit.WriteAsync("bin/" + name, "not from agni", cancellationToken).ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(2, refused.ExitCode, refused.Output);
                Check.Contains("a file is there that Agni did not write, so it was left as it is", refused.Error);
                Check.Equal("not from agni", await File.ReadAllTextAsync(mine, cancellationToken).ConfigureAwait(false));
                File.Delete(mine);

                await kit.WriteAsync("Directory.Build.props", "<Project><Import Project=\"missing.props\" /></Project>", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync("Directory.Build.rsp", "-unknown-switch", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Equal("Built cli-hello.agni into bin/" + name + ".\n", result.Output, "standard output");
                Check.SameItems([name], Directory.EnumerateFileSystemEntries(bin).Select(p => Path.GetFileName(p)), "files in bin");
                byte[] first = await File.ReadAllBytesAsync(mine, cancellationToken).ConfigureAwait(false);
                Check.True(first.AsSpan().IndexOf(Encoding.UTF8.GetBytes(global::Agni.Cli.NativeBuild.Record(global::Agni.Runtime.JsonVersion.Oldest)[..global::Agni.Emit.NativeOutput.RecordStart.Length] + "\nAgni ")) >= 0, "the program carries its record");
                Check.Equal(-1, first.AsSpan().IndexOf(Encoding.UTF8.GetBytes(global::Agni.Cli.NativeBuild.FolderStart)), "no path of the build folder");
                string sample = await File.ReadAllTextAsync(CliKit.SamplePath("cli-hello.agni"), cancellationToken).ConfigureAwait(false);
                ProcessResult run = await ProcessRun.RunAsync(mine, [], kit.Folder, environment: null, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, "the built program's exit code");
                Check.Equal(string.Join("\n", CliKit.ExpectedLines(sample)) + "\n", run.Output.ReplaceLineEndings("\n"), "the built program's output");
                var environment = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal)
                {
                    ["PublishAot"] = "false",
                    ["CustomBeforeMicrosoftCommonProps"] = Path.Combine(kit.Folder, "missing.props"),
                    ["LIBRARY_PATH"] = kit.Folder,
                };
                ProcessResult again = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, "build", "cli-hello.agni"], kit.Folder, environment, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, again.ExitCode, again.Error);
                byte[] second = await File.ReadAllBytesAsync(mine, cancellationToken).ConfigureAwait(false);
                Check.True(first.AsSpan().SequenceEqual(second), "the same source gives the same bytes");
            }),
            ("build writes nothing when the file has errors", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-errors");
                await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-type-error.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("error AGNI2005", result.Error);
                Check.SameItems(["cli-type-error.agni"], kit.FileNames(), "nothing written");
            }),
            ("build in json names the written files", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-json");
                await kit.CopySampleAsync("cli-exit-code.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-exit-code.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                JsonElement root = doc.RootElement;
                Check.Equal("build", root.GetProperty("command").GetString(), "command");
                Check.Equal("built", root.GetProperty("status").GetString(), "status");
                JsonElement files = root.GetProperty("files");
                Check.True(File.Exists(files.GetProperty("program").GetString()), "the program exists");
                Check.Equal(0, files.GetProperty("beside").GetArrayLength(), "nothing is needed beside it");
                Check.True(files.GetProperty("program").GetString()!.EndsWith(Path.Combine("bin", global::Agni.Emit.NativeOutput.FileName("cli-exit-code")), StringComparison.Ordinal), "program path");
            }),
            ("build into a folder it cannot write gives AGNI3680, leaves bin/ as it was, and keeps a BROKEN verdict", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-read-only");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync("half.agni", "fn half_up(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result * 2 >= n\n{\n    return n / 2\n}\n\nfn main() {\n    print(\"{half_up(7)}\")\n}\n", cancellationToken).ConfigureAwait(false);
                string bin = Path.Combine(kit.Folder, "bin");
                Directory.CreateDirectory(bin);
                Directory.CreateDirectory(Path.Combine(kit.Folder, ".agni"));
                string old = Path.Combine(bin, "cli-hello.dll");
                await File.WriteAllTextAsync(old, "old", cancellationToken).ConfigureAwait(false);
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                UnixFileMode open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                File.SetUnixFileMode(kit.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                try
                {
                    string probe = Path.Combine(bin, "probe");
                    try
                    {
                        await File.WriteAllTextAsync(probe, "x", cancellationToken).ConfigureAwait(false);
                        File.Delete(probe);
                        return;
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                    ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                    Check.Equal(2, result.ExitCode, "exit code: " + result.Error);
                    Check.Contains("error AGNI3680: agni could not write 'bin', so the command stopped: ", result.Error);
                    Check.DoesNotContain("internal error", result.Error);
                    Check.SameItems(["cli-hello.dll"], Directory.EnumerateFiles(bin).Select(p => Path.GetFileName(p)), "bin/ is left as it was");
                    Check.Equal("old", await File.ReadAllTextAsync(old, cancellationToken).ConfigureAwait(false), "the old program is kept");
                    ProcessResult json = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--json").ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(json.Output);
                    Check.Equal("not-written", doc.RootElement.GetProperty("status").GetString(), "status");
                    Check.Equal("AGNI3680", doc.RootElement.GetProperty("code").GetString(), "code");
                    File.SetUnixFileMode(Path.Combine(kit.Folder, "half.agni"), UnixFileMode.UserRead);
                    ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "half.agni", "--generated").ConfigureAwait(false);
                    Check.Equal(1, generated.ExitCode, "a BROKEN function keeps exit code 1: " + generated.Output + generated.Error);
                    Check.Contains("BROKEN", generated.Output);
                    Check.Contains("not saved: 'half.agni' could not be written", generated.Output);
                }
                finally
                {
                    File.SetUnixFileMode(kit.Folder, open);
                    File.SetUnixFileMode(bin, open);
                    File.SetUnixFileMode(Path.Combine(kit.Folder, "half.agni"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }),
            ("a bin holding Agni.Runtime.dll from another Agni version stops the build with AGNI3681 and stays as it was", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-other-runtime");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string fixture = Path.Combine(kit.Folder, "fixture");
                ProcessResult made = await ProcessRun.RunAsync(ProcessRun.DotnetPath(),
                    ["build", Path.Combine(Repo.Root, "tests", "_fixtures", "Package", "Package.csproj"), "-nologo", "-v", "q", "-m:1", "-p:UseSharedCompilation=false",
                        "-p:AssemblyName=Agni.Runtime", "-p:Version=0.9.9", "-p:ArtifactsPath=" + Path.Combine(Repo.Root, "artifacts", "OtherRuntimeFixture"), "-o", fixture],
                    Repo.Root, environment: null, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, made.ExitCode, made.Output + made.Error);
                string bin = Directory.CreateDirectory(Path.Combine(kit.Folder, "bin")).FullName;
                string planted = Path.Combine(bin, "Agni.Runtime.dll");
                File.Copy(Path.Combine(fixture, "Agni.Runtime.dll"), planted);
                byte[] before = await File.ReadAllBytesAsync(planted, cancellationToken).ConfigureAwait(false);
                string used = typeof(global::Agni.Runtime.SourceLocation).Assembly
                    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
                ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code: " + result.Output + result.Error);
                Check.Contains("error AGNI3681: The output folder '", result.Error);
                Check.Contains("' already holds Agni.Runtime.dll from Agni 0.9.9, but this build uses Agni " + used + ", so nothing was written. "
                    + "Programs and libraries built by different Agni versions cannot share one folder. "
                    + "Delete the old outputs in that folder (with Agni.Sdk, run dotnet clean), then build again.", result.Error);
                Check.SameItems([planted], Directory.GetFileSystemEntries(bin), "bin/ is left as it was");
                byte[] after = await File.ReadAllBytesAsync(planted, cancellationToken).ConfigureAwait(false);
                Check.True(before.SequenceEqual(after), "the other runtime is kept");
            }),
            ("a failed lock open leaves writable output alone", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-lock-unavailable");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string bin = Directory.CreateDirectory(Path.Combine(kit.Folder, "bin")).FullName;
                Directory.CreateDirectory(Path.Combine(kit.Folder, ".agni", "bin.lock"));
                string program = await kit.WriteAsync("bin/cli-hello.dll", "old", cancellationToken).ConfigureAwait(false);
                ProcessResult failed = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(2, failed.ExitCode, failed.Error);
                Check.Contains("AGNI3680", failed.Error);
                Check.Contains("bin.lock", failed.Error);
                Check.Equal("old", await File.ReadAllTextAsync(program, cancellationToken).ConfigureAwait(false));
                Check.SameItems([Path.GetFullPath(program)], Directory.GetFileSystemEntries(bin), "the build leaves bin alone");
            }),
            ("an alias uses the resolved output lock before touching staging", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("build-lock-alias");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string real = Directory.CreateDirectory(Path.Combine(kit.Folder, "real")).FullName;
                string output = Directory.CreateDirectory(Path.Combine(real, "output")).FullName;
                string staging = Path.Combine(output, ".agni-new-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                Directory.CreateSymbolicLink(Path.Combine(kit.Folder, "alias"), real);
                Directory.CreateSymbolicLink(Path.Combine(kit.Folder, "bin"), Path.Combine("alias", "output"));
                Directory.CreateDirectory(Path.Combine(real, ".agni", "output.lock"));
                ProcessResult failed = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(2, failed.ExitCode, failed.Output + failed.Error);
                Check.Contains("AGNI3680", failed.Error);
                Check.Contains("real/.agni/output.lock", failed.Error);
                Check.True(Directory.Exists(staging), "publication never touches another build's staging");

                string link = Path.Combine(kit.Folder, "bin");
                Directory.Delete(link);
                Directory.CreateSymbolicLink(link, Path.Combine("alias", "output", "..", "output"));
                ProcessResult ambiguous = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(2, ambiguous.ExitCode, ambiguous.Output + ambiguous.Error);
                Check.Contains("AGNI3680", ambiguous.Error);
                Check.Contains("an output symbolic link contains '..' after a directory name", ambiguous.Error);
                Check.True(Directory.Exists(staging), "the refused alias leaves staging in place");
            }),
            ("a stale lock without write permission must be made writable before publishing", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("build-lock-permissions");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                Directory.CreateDirectory(Path.Combine(kit.Folder, ".agni"));
                string path = await kit.WriteAsync(".agni/bin.lock", string.Empty, cancellationToken).ConfigureAwait(false);
                File.SetUnixFileMode(path, UnixFileMode.UserRead);
                ProcessResult failed = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(2, failed.ExitCode, failed.Output + failed.Error);
                Check.Contains("AGNI3680", failed.Error);
                Check.Contains(".agni/bin.lock", failed.Error);
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "no output is published");

                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                ProcessResult rebuilt = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(0, rebuilt.ExitCode, rebuilt.Output + rebuilt.Error);
            }),
            ("a Unix build refuses publication with file locking disabled", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("build-lock-disabled");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                var environment = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal)
                {
                    ["DOTNET_SYSTEM_IO_DISABLEFILELOCKING"] = "1",
                };
                ProcessResult failed = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, "build", "cli-hello.agni"],
                    kit.Folder, environment, cancellationToken).ConfigureAwait(false);
                Check.Equal(2, failed.ExitCode, failed.Error);
                Check.Contains("AGNI3680", failed.Error);
                Check.Contains("exclusive file locking is unavailable", failed.Error);
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "no output is published");
            }),
            ("a PDB directory leaves the prior DLL in place", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-pdb-directory");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string bin = Directory.CreateDirectory(Path.Combine(kit.Folder, "bin")).FullName;
                Directory.CreateDirectory(Path.Combine(bin, "cli-hello.pdb"));
                string old = await kit.WriteAsync("bin/cli-hello.dll", "old", cancellationToken).ConfigureAwait(false);
                ProcessResult failed = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, failed.ExitCode, failed.Error);
                Check.Contains("AGNI3680", failed.Error);
                Check.Contains("cli-hello.pdb", failed.Error);
                Check.Equal("old", await File.ReadAllTextAsync(old, cancellationToken).ConfigureAwait(false));
            }),
            ("an interrupted publication preserves backups until recovery can finish", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-recovery");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string staging = Path.Combine("bin", ".agni-new-" + Guid.NewGuid().ToString("N"));
                string pending = Path.Combine(staging, ".pending", "cli-hello.dll");
                Directory.CreateDirectory(Path.Combine(kit.Folder, pending));
                string prior = await kit.WriteAsync(Path.Combine(pending, "previous"), "old", cancellationToken).ConfigureAwait(false);
                string placed = Path.Combine(kit.Folder, "bin", "cli-hello.dll");
                Directory.CreateDirectory(placed);
                await kit.WriteAsync(Path.Combine(staging, "cli-hello.dll"), "next", cancellationToken).ConfigureAwait(false);
                ProcessResult blocked = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, blocked.ExitCode, blocked.Error);
                Check.Contains("the previous build could not be restored", blocked.Error);
                Check.Contains("move any conflicting output file or folder outside the output folder before retrying", blocked.Error);
                Check.Equal("old", await File.ReadAllTextAsync(prior, cancellationToken).ConfigureAwait(false));

                Directory.Delete(placed);
                await kit.WriteAsync("bin/cli-hello.dll", "written by another tool", cancellationToken).ConfigureAwait(false);
                ProcessResult collision = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, collision.ExitCode, collision.Error);
                Check.Contains("move any conflicting output file or folder outside the output folder before retrying", collision.Error);
                Check.Equal("written by another tool", await File.ReadAllTextAsync(placed, cancellationToken).ConfigureAwait(false));
                Check.Equal("old", await File.ReadAllTextAsync(prior, cancellationToken).ConfigureAwait(false));
                File.Move(placed, Path.Combine(kit.Folder, "moved-output.dll"));
                string pdb = Directory.CreateDirectory(Path.Combine(kit.Folder, "bin", "cli-hello.pdb")).FullName;
                ProcessResult recovered = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, recovered.ExitCode, recovered.Error);
                Check.Contains("cli-hello.pdb", recovered.Error);
                Check.Equal("old", await File.ReadAllTextAsync(placed, cancellationToken).ConfigureAwait(false));
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, staging)), "the recovered journal is removed");

                Directory.Delete(pdb);
                ProcessResult rebuilt = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(0, rebuilt.ExitCode, rebuilt.Error);
            }),
            ("compiled confirmation write errors preserve failing verdicts and source", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("confirmation-write-failure");
                const string source = "fn half_up(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result * 2 >= n\n{\n    return n / 2\n}\n\nfn main() { print(\"{half_up(7)}\") }\n";
                string path = await kit.WriteAsync("half.agni", source, cancellationToken).ConfigureAwait(false);
                string blocked = await kit.WriteAsync("blocked", "blocks creation of the confirmation folder", cancellationToken).ConfigureAwait(false);
                var environment = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal)
                {
                    ["TMPDIR"] = blocked,
                    ["TMP"] = blocked,
                    ["TEMP"] = blocked,
                };
                (string[] Arguments, string Verdict)[] commands =
                [
                    (["test", "half.agni", "--generated", "--save"], "BROKEN"),
                    (["verify", "half.agni", "--save"], "Broken"),
                ];
                foreach (var command in commands)
                {
                    ProcessResult failed = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, .. command.Arguments],
                        kit.Folder, environment, cancellationToken).ConfigureAwait(false);
                    Check.Equal(1, failed.ExitCode, failed.Output + failed.Error);
                    Check.True(failed.Output.Contains(command.Verdict, StringComparison.Ordinal), failed.Output + failed.Error);
                    Check.Contains("compiled confirmation could not write", failed.Output);
                    Check.Equal(source, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
                }
            }),
            ("recovery restores a deleted published file and leaves legacy backups for manual recovery", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-deleted-output");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string staging = Path.Combine("bin", ".agni-new-" + Guid.NewGuid().ToString("N"));
                string entry = Path.Combine(staging, ".pending", "cli-hello.dll");
                Directory.CreateDirectory(Path.Combine(kit.Folder, entry));
                await kit.WriteAsync(Path.Combine(entry, "previous"), "old", cancellationToken).ConfigureAwait(false);
                string obstacle = Directory.CreateDirectory(Path.Combine(kit.Folder, "bin", "cli-hello.pdb")).FullName;
                ProcessResult recovered = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, recovered.ExitCode, recovered.Output + recovered.Error);
                Check.Contains("cli-hello.pdb", recovered.Error);
                Check.Equal("old", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "bin", "cli-hello.dll"), cancellationToken).ConfigureAwait(false));
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, staging)), "the recovered journal is removed");

                Directory.Delete(obstacle);
                Directory.CreateDirectory(Path.Combine(kit.Folder, staging, ".old"));
                string backup = await kit.WriteAsync(Path.Combine(staging, ".old", "cli-hello.dll"), "legacy", cancellationToken).ConfigureAwait(false);
                ProcessResult legacy = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, legacy.ExitCode, legacy.Output + legacy.Error);
                Check.Contains("move the entire recovery folder outside the output folder", legacy.Error);
                Check.Equal("legacy", await File.ReadAllTextAsync(backup, cancellationToken).ConfigureAwait(false));
            }),
            ("recovery leaves an output file another program wrote after the interruption and replaces only what agni wrote", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-foreign-output");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                string staging = Path.Combine("bin", ".agni-new-" + Guid.NewGuid().ToString("N"));
                string entry = Path.Combine(staging, ".pending", "cli-hello.dll");
                Directory.CreateDirectory(Path.Combine(kit.Folder, entry));
                string prior = await kit.WriteAsync(Path.Combine(entry, "previous"), "old", cancellationToken).ConfigureAwait(false);
                byte[] ours = Encoding.UTF8.GetBytes("written by agni");
                await kit.WriteAsync(Path.Combine(entry, "written"), ours.Length + " " + Convert.ToHexStringLower(SHA256.HashData(ours)), cancellationToken).ConfigureAwait(false);
                string placed = await kit.WriteAsync("bin/cli-hello.dll", "written by another tool", cancellationToken).ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
                Check.Contains(Path.Combine("bin", "cli-hello.dll"), refused.Error);
                Check.Contains("Another program wrote this file after the interrupted build, so Agni left it as it is. Move it out of the output folder or delete it, then build again", refused.Error);
                Check.Equal("written by another tool", await File.ReadAllTextAsync(placed, cancellationToken).ConfigureAwait(false));
                Check.Equal("old", await File.ReadAllTextAsync(prior, cancellationToken).ConfigureAwait(false));

                await File.WriteAllBytesAsync(placed, ours, cancellationToken).ConfigureAwait(false);
                ProcessResult recovered = await kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild").ConfigureAwait(false);
                Check.Equal(0, recovered.ExitCode, recovered.Output + recovered.Error);
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, staging)), "the recovered journal is removed");
            }),
            ("a writable failing source can be replaced by either save command", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("save-writable-source");
                const string source = "fn half_up(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result * 2 >= n\n{\n    return n / 2\n}\n";
                (string[] Arguments, string TestName, string Output)[] commands =
                [
                    (["test", "half.agni", "--generated", "--save"], "half_up generated failing input", "saved as the test"),
                    (["verify", "half.agni", "--save"], "half_up verify failing input", "Compiled confirmation:"),
                ];
                foreach (var command in commands)
                {
                    string path = await kit.WriteAsync("half.agni", source, cancellationToken).ConfigureAwait(false);
                    ProcessResult saved = await kit.AgniAsync(cancellationToken, command.Arguments).ConfigureAwait(false);
                    Check.Equal(1, saved.ExitCode, saved.Output + saved.Error);
                    Check.Contains(command.Output, saved.Output);
                    Check.DoesNotContain("not saved", saved.Output);
                    Check.Contains("test \"" + command.TestName + "\"", await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
                }
            }),
            ("run and test use a private folder that nobody can prepare, and clean it up", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("private-folders");
                await kit.WriteAsync("main.agni", "fn main() {\n    print(\"hello\")\n}\n\ntest \"one\" {\n    assert 1 == 1\n}\n", cancellationToken).ConfigureAwait(false);
                string temp = Directory.CreateDirectory(Path.Combine(kit.Folder, "temp")).FullName;
                string[] prepared = [Path.Combine(temp, "agni-run"), Path.Combine(temp, "agni-test")];
                foreach (string file in prepared)
                {
                    await File.WriteAllTextAsync(file, "made by another person", cancellationToken).ConfigureAwait(false);
                }

                var environment = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal)
                {
                    ["TMPDIR"] = temp,
                    ["TMP"] = temp,
                    ["TEMP"] = temp,
                };
                foreach (string command in new[] { "run", "test" })
                {
                    ProcessResult ran = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, command, "main.agni"],
                        kit.Folder, environment, cancellationToken).ConfigureAwait(false);
                    Check.Equal(0, ran.ExitCode, command + ": " + ran.Error);
                    Check.SameItems(prepared, Directory.EnumerateFileSystemEntries(temp, "agni-*"), "all private files are removed");
                }

                string missing = Path.Combine(kit.Folder, "missing");
                var absent = new Dictionary<string, string?>(environment, StringComparer.Ordinal) { ["TMPDIR"] = missing, ["TMP"] = missing, ["TEMP"] = missing };
                ProcessResult without = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Program, "run", "main.agni"], kit.Folder, absent, cancellationToken).ConfigureAwait(false);
                Check.Equal(2, without.ExitCode, without.Error);
                Check.Contains("the folder for temporary files does not exist", without.Error);
                Check.Contains(OperatingSystem.IsWindows() ? "set TMP to" : "set TMPDIR to", without.Error);
                Check.DoesNotContain("another program", without.Error);

                using var stopped = new CancellationTokenSource();
                await stopped.CancelAsync().ConfigureAwait(false);
                using var gone = new GoneTerminal();
                foreach (string[] arguments in new string[][] { ["run", "main.agni"], ["run", "main.agni", "--json"] })
                {
                    Check.Equal(130, await AgniCommandLine.RunAsync(arguments, gone, gone, stopped.Token).ConfigureAwait(false), "stopped by closing the terminal window");
                }

                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                await kit.WriteAsync("long.agni", "fn main() {\n    print(\"started\")\n    var n = 0\n    while n >= 0 {\n        n = (n + 1) % 1000\n    }\n}\n\ntest \"long\" {\n    main()\n}\n", cancellationToken).ConfigureAwait(false);
                foreach ((string command, string signal) in new[] { ("run", "-TERM"), ("run", "-HUP"), ("test", "-TERM") })
                {
                    var start = new ProcessStartInfo(ProcessRun.DotnetPath(), [Agni.Program, command, "long.agni"])
                    {
                        WorkingDirectory = kit.Folder,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    start.Environment["TMPDIR"] = temp;
                    using Process process = Process.Start(start)!;
                    try
                    {
                        if (command == "run")
                        {
                            Check.Equal("started", await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false));
                        }
                        else
                        {
                            while (!Directory.EnumerateFiles(temp, "long.runtimeconfig.json", SearchOption.AllDirectories).Any())
                            {
                                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                            }
                        }

                        using Process kill = Process.Start("/bin/kill", [signal, process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                        await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
                        Check.SameItems(prepared, Directory.EnumerateFileSystemEntries(temp, "agni-*"), command + " " + signal + ": the private folder is removed");
                        Check.Equal(130, process.ExitCode, command + " " + signal);
                    }
                    finally
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                        }
                    }
                }
            }),
            ("two builds of one folder at once both succeed and leave a working program", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("build-twice");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult[] results = await Task.WhenAll(
                    kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild"),
                    kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild"),
                    kit.AgniAsync(cancellationToken, "build", "cli-hello.agni", "--msbuild")).ConfigureAwait(false);
                foreach (ProcessResult result in results)
                {
                    Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                }

                string bin = Path.Combine(kit.Folder, "bin");
                Check.SameItems(
                    ["Agni.Runtime.dll", "cli-hello.dll", "cli-hello.pdb", "cli-hello.runtimeconfig.json"],
                    Directory.EnumerateFiles(bin).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal),
                    "only the program's files are in bin/");
                Check.SameItems([], Directory.EnumerateDirectories(bin), "no staging folder is left in bin/");
                ProcessResult run = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Path.Combine(bin, "cli-hello.dll")], kit.Folder, environment: null, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, run.Error);
                Check.Equal("hello from agni\ntotal 10\n", run.Output.ReplaceLineEndings("\n"), "the built program runs");
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static Task Check_and_build_command_forms(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Missing or invalid files", A_missing_file_or_a_file_that_is_not_agni_is_a_usage_error),
                ("Unavailable commands", Commands_without_a_file_are_usage_errors),
                ("Help for built commands", Help_of_a_built_command_says_what_works),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task A_missing_file_or_a_file_that_is_not_agni_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("usage");
        await kit.WriteAsync("notes.txt", "hello", cancellationToken).ConfigureAwait(false);
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "build", "nothere.agni").ConfigureAwait(false);
        Check.Equal(2, missing.ExitCode, "missing file");
        Check.Contains("The file 'nothere.agni' was not found.", missing.Error);
        ProcessResult wrong = await kit.AgniAsync(cancellationToken, "check", "notes.txt").ConfigureAwait(false);
        Check.Equal(2, wrong.ExitCode, "not an Agni file");
        Check.Contains("'notes.txt' is not an Agni file: Agni files end in .agni.", wrong.Error);
        ProcessResult two = await kit.AgniAsync(cancellationToken, "fmt", "a.agni", "b.agni").ConfigureAwait(false);
        Check.Equal(2, two.ExitCode, "two files");
        Check.Contains("'agni fmt' takes one .agni file and nothing after it, but 'b.agni' came after 'a.agni'.", two.Error);
        Check.True(!two.Error.Contains("Agni programs cannot read extra words yet.", StringComparison.Ordinal), "only run gives the program reason");
        Check.SameItems(["notes.txt"], kit.FileNames(), "nothing written");
    }

    private static async Task Commands_without_a_file_are_usage_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("not-built");
        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        string[][] lines =
        [
            ["test"],
            ["contracts"],
            ["build"],
            ["verify", "--bounded", "8"],
        ];
        foreach (string[] line in lines)
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, line).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, string.Join(' ', line));
            Check.Contains("needs an .agni file", result.Error);
        }

        Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
    }

    private static async Task Help_of_a_built_command_says_what_works(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("help");
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "--help").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Usage: agni run <file.agni>", result.Output);
        Check.Contains("runs the program and deletes the folder", result.Output);
        Check.Contains("70 when Agni stopped the program", result.Output);
        Check.Contains("Ctrl+C gives 130", result.Output);
    }

    private sealed class GoneTerminal : StringWriter
    {
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException("Input/output error"));
    }
}
