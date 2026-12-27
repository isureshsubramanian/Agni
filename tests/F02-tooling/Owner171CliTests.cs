using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Owner171CliTests
{
    private const string ExtraWords = "Agni programs cannot read extra words yet.";

    internal static async Task Fmt_check_reports_layout_and_leaves_files_alone(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("d166 fmt check passes a file in layout and changes nothing", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-check-same");
                string path = await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                DateTime written = File.GetLastWriteTimeUtc(path);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "cli-hello.agni", "--check").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Equal("cli-hello.agni is already in the standard layout.\n", result.Output, "standard output");
                Check.Equal(string.Empty, result.Error, "standard error");
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(before.AsSpan().SequenceEqual(after), "same bytes");
                Check.Equal(written, File.GetLastWriteTimeUtc(path), "file not rewritten");
            }),
            ("d166 fmt check fails a messy file names it and changes nothing", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-check-messy");
                string path = await kit.CopySampleAsync("formatter-messy-basic.agni", cancellationToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "formatter-messy-basic.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Equal(
                    "formatter-messy-basic.agni is not in the standard layout. Run 'agni fmt formatter-messy-basic.agni' to rewrite it.\n"
                    + "formatter-messy-basic.agni:1: the spaces at the start or end of this line differ from the standard layout:\n"
                    + "  file has:     '// header comment   '\n"
                    + "  layout wants: '// header comment'\n",
                    result.Error,
                    "standard error");
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(before.AsSpan().SequenceEqual(after), "same bytes");
            }),
            ("d166 fmt check of a broken file gives 1 and the reason", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-check-broken");
                string path = await kit.CopySampleAsync("cli-broken.agni", cancellationToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "cli-broken.agni", "--check").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Contains("cli-broken.agni could not be checked. The file has 1 syntax error (first: AGNI1103 at line 3:", result.Error);
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(before.AsSpan().SequenceEqual(after), "same bytes");
            }),
            ("d166 fmt check counts a byte order mark as out of layout", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-check-bom");
                string path = Path.Combine(kit.Folder, "marked.agni");
                byte[] marked = [0xEF, 0xBB, 0xBF, .. "fn main() {\n    print(\"x\")\n}\n"u8.ToArray()];
                await File.WriteAllBytesAsync(path, marked, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "marked.agni", "--check").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(marked.AsSpan().SequenceEqual(after), "mark kept: --check changes nothing");

                ProcessResult json = await kit.AgniAsync(cancellationToken, "fmt", "marked.agni", "--check", "--json").ConfigureAwait(false);
                Check.Equal(1, json.ExitCode, "JSON exit code");
                using JsonDocument document = JsonDocument.Parse(json.Output);
                JsonElement difference = document.RootElement.GetProperty("firstDifference");
                Check.Equal(1, difference.GetProperty("line").GetInt32(), "BOM line");
                Check.Equal("\uFEFFfn main() {", difference.GetProperty("fileHas").GetString(), "line with BOM");
                Check.Equal("fn main() {", difference.GetProperty("layoutWants").GetString(), "line without BOM");
            }),
            ("d166 fmt check in json gives the status", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-check-json");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync("tidy.agni", "fn   main( ){\nprint(\"x\")\n}\n", cancellationToken).ConfigureAwait(false);
                await kit.WriteAsync("last.agni", "fn main() {\n    print(\"x\")\n}", cancellationToken).ConfigureAwait(false);
                await kit.CopySampleAsync("cli-broken.agni", cancellationToken).ConfigureAwait(false);

                (string File, int Code, string Status, int? Line, string? FileHas, string? LayoutWants)[] cases =
                [
                    ("cli-hello.agni", 0, "unchanged", null, null, null),
                    ("tidy.agni", 1, "needs-formatting", 1, "fn   main( ){", "fn main() {"),
                    ("last.agni", 1, "needs-formatting", 3, "}", "}\n"),
                    ("cli-broken.agni", 1, "not-formatted", null, null, null),
                ];
                foreach ((string file, int code, string status, int? line, string? fileHas, string? layoutWants) in cases)
                {
                    ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", file, "--check", "--json").ConfigureAwait(false);
                    Check.Equal(code, result.ExitCode, file + " exit code");
                    Check.Equal(string.Empty, result.Error, file + " standard error");
                    using JsonDocument doc = JsonDocument.Parse(result.Output);
                    JsonElement root = doc.RootElement;
                    Check.Equal("fmt", root.GetProperty("command").GetString(), "command");
                    Check.Equal(status, root.GetProperty("status").GetString(), file + " status");
                    Check.Equal(code == 0, root.GetProperty("ok").GetBoolean(), file + " ok");
                    Check.True(!root.GetProperty("changed").GetBoolean(), file + " changed nothing");
                    Check.Equal(code, root.GetProperty("exitCode").GetInt32(), file + " exitCode");
                    Check.Equal(line.HasValue, root.TryGetProperty("firstDifference", out JsonElement difference), file + " difference presence");
                    if (line is int expectedLine)
                    {
                        Check.Equal(file, difference.GetProperty("file").GetString(), file + " difference file");
                        Check.Equal(expectedLine, difference.GetProperty("line").GetInt32(), file + " difference line");
                        Check.Equal(fileHas, difference.GetProperty("fileHas").GetString(), file + " existing line");
                        Check.Equal(layoutWants, difference.GetProperty("layoutWants").GetString(), file + " expected line");
                    }
                }

                Check.Equal("fn   main( ){\nprint(\"x\")\n}\n", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "tidy.agni"), cancellationToken).ConfigureAwait(false), "tidy.agni untouched");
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

    internal static async Task D166_check_option_is_listed_for_fmt_only(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("fmt-check-help");
        ProcessResult help = await kit.AgniAsync(cancellationToken, "fmt", "--help").ConfigureAwait(false);
        Check.Equal(0, help.ExitCode, "help exit code");
        Check.Contains("--check", help.Output);
        Check.Contains("With --check nothing is changed", help.Output);

        await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult wrong = await kit.AgniAsync(cancellationToken, "check", "cli-hello.agni", "--check").ConfigureAwait(false);
        Check.Equal(2, wrong.ExitCode, "--check belongs to fmt");
        Check.Contains("The command 'check' has no option '--check'.", wrong.Error);
    }

    internal static async Task Single_file_commands_refuse_extra_words(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("d168 run refuses extra words and runs nothing", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("run-extra");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-hello.agni", "Ana").ConfigureAwait(false);
                Check.Equal(2, result.ExitCode, "usage error");
                Check.Equal(string.Empty, result.Output, "nothing ran");
                Check.Equal("'agni run' takes one .agni file and nothing after it, but 'Ana' came after 'cli-hello.agni'. " + ExtraWords + "\n", result.Error, "standard error");

                ProcessResult json = await kit.AgniAsync(cancellationToken, "run", "cli-hello.agni", "Ana", "Bo", "--json").ConfigureAwait(false);
                Check.Equal(2, json.ExitCode, "usage error in json");
                using JsonDocument doc = JsonDocument.Parse(json.Output);
                Check.Equal("usage-error", doc.RootElement.GetProperty("status").GetString(), "status");
                string problem = doc.RootElement.GetProperty("problems")[0].GetString()!;
                Check.Contains("'Ana' 'Bo' came after", problem);
                Check.Contains(ExtraWords, problem);
            }),
            ("d168 check build and fmt refuse extra words too", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("extra-words");
                await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                foreach (string command in new[] { "check", "build", "fmt" })
                {
                    ProcessResult result = await kit.AgniAsync(cancellationToken, command, "cli-hello.agni", "extra").ConfigureAwait(false);
                    Check.Equal(2, result.ExitCode, command + " exit code");
                    Check.Contains($"'agni {command}' takes one .agni file and nothing after it, but 'extra' came after 'cli-hello.agni'.", result.Error);
                    Check.True(!result.Error.Contains(ExtraWords, StringComparison.Ordinal), command + " does not mention programs");
                }

                Check.SameItems(["cli-hello.agni"], kit.FileNames(), "nothing written");
                ProcessResult help = await kit.AgniAsync(cancellationToken, "run", "--help").ConfigureAwait(false);
                Check.Contains("Usage: agni run <file.agni> [options]", help.Output);
                Check.Contains(ExtraWords, help.Output);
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

    internal static async Task D169_run_in_json_of_a_file_with_errors_says_not_built(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("run-errors-json");
        await kit.CopySampleAsync("cli-type-error.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "cli-type-error.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("run", root.GetProperty("command").GetString(), "command");
        Check.Equal("not-built", root.GetProperty("status").GetString(), "status");
        Check.Equal(1, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.Equal("AGNI2005", root.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "the mistake is listed");
        Check.True(!root.TryGetProperty("output", out _), "nothing ran, so there is no program output");
    }

    internal static async Task D171_debug_file_maps_the_path_and_stop_message_keeps_the_typed_path(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("pdb-path");
        Directory.CreateDirectory(Path.Combine(kit.Folder, "shop"));
        string source = Path.Combine(kit.Folder, "shop", "cli-stop.agni");
        await File.WriteAllBytesAsync(source, await File.ReadAllBytesAsync(CliKit.SamplePath("cli-stop.agni"), cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);

        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", "shop/cli-stop.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, build.ExitCode, "build exit code: " + build.Error);
        string pdbPath = Path.Combine(kit.Folder, "shop", "bin", "cli-stop.pdb");
        byte[] pdbBytes = await File.ReadAllBytesAsync(pdbPath, cancellationToken).ConfigureAwait(false);
        using (MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbImage([.. pdbBytes]))
        {
            MetadataReader pdb = provider.GetMetadataReader();
            string name = pdb.GetString(pdb.GetDocument(pdb.Documents.Single()).Name);
            Check.Equal(DocumentPaths.Root + "cli-stop.agni", name, "the debug file names the file under the fixed root");
            Check.Equal(-1, pdbBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Path.GetFileName(kit.Folder))), "the build folder is not written into the debug file");
            Check.True(File.Exists(Path.Combine(kit.Folder, "shop", name[DocumentPaths.Root.Length..])), "the mapped name leads back to the Agni file from the source folder: " + name);
        }

        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "shop/cli-stop.agni").ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "run exit code");
        Check.Equal("Agni stopped the program: division by zero in 7 / 0 at cli-stop.agni:7:15\n", run.Error, "with no agni.toml the stop names the file from its own folder");

        await kit.WriteAsync("agni.toml", "# the project folder\n", cancellationToken).ConfigureAwait(false);
        foreach (string typed in new[] { "shop/cli-stop.agni", "./shop/cli-stop.agni", source })
        {
            ProcessResult inProject = await kit.AgniAsync(cancellationToken, "run", typed).ConfigureAwait(false);
            Check.Equal(70, inProject.ExitCode, "run exit code for " + typed);
            Check.Equal("Agni stopped the program: division by zero in 7 / 0 at shop/cli-stop.agni:7:15\n", inProject.Error,
                "the stop names the file from the project folder with / however it was typed: " + typed);
        }
    }
}
