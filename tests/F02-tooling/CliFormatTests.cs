using System.Text.Json;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Tooling;

internal static class CliFormatTests
{
    [Test(Smoke = true)]
    private static Task Format_rewrite_check_and_diagnostics(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Rewrites", Fmt_rewrites_only_files_that_need_formatting),
                ("Syntax errors", Fmt_reports_syntax_errors_in_text_and_json),
                ("Dry run results", Owner171CliTests.Fmt_check_reports_layout_and_leaves_files_alone),
                ("Dry run option scope", Owner171CliTests.D166_check_option_is_listed_for_fmt_only),
                ("CRLF in dry run", FormatAndFilterTests.Check_preserves_crlf),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Fmt_rewrites_only_files_that_need_formatting(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("fmt rewrites a messy file in the standard layout", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-messy");
                string path = await kit.CopySampleAsync("formatter-messy-basic.agni", cancellationToken).ConfigureAwait(false);
                string expected = await File.ReadAllTextAsync(CliKit.SamplePath("formatter-messy-basic.expected.agni"), cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "formatter-messy-basic.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Equal("Formatted formatter-messy-basic.agni.\n", result.Output, "standard output");
                Check.Equal(expected, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "file text");
            }),
            ("fmt gives the reason it could not write to a read-only file", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-read-only");
                const string source = "fn  main() {}\n";
                string path = await kit.WriteAsync("locked.agni", source, cancellationToken).ConfigureAwait(false);
                FileAttributes original = File.GetAttributes(path);
                try
                {
                    File.SetAttributes(path, original | FileAttributes.ReadOnly);
                    ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "locked.agni", "--json").ConfigureAwait(false);
                    Check.Equal(2, result.ExitCode, result.Error);
                    using JsonDocument json = JsonDocument.Parse(result.Output);
                    Check.Equal("not-written", json.RootElement.GetProperty("status").GetString(), "status");
                    Check.Equal("AGNI3680", json.RootElement.GetProperty("code").GetString(), "code");
                    Check.Contains("the folder or the file is read-only", json.RootElement.GetProperty("message").GetString()!);
                    Check.Equal(source, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "file text");
                }
                finally
                {
                    File.SetAttributes(path, original);
                }
            }),
            ("fmt follows a linked folder before applying a parent step", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("fmt-linked-parent");
                const string source = "fn  main() {}\n";
                string decoy = await kit.WriteAsync("a.agni", source, cancellationToken).ConfigureAwait(false);
                string other = Path.Combine(kit.Folder, "other");
                Directory.CreateDirectory(Path.Combine(other, "deep"));
                string target = await kit.WriteAsync(Path.Combine("other", "a.agni"), source, cancellationToken).ConfigureAwait(false);
                Directory.CreateSymbolicLink(Path.Combine(kit.Folder, "ld"), Path.Combine("other", "deep"));
                File.CreateSymbolicLink(Path.Combine(kit.Folder, "link.agni"), Path.Combine("ld", "..", "a.agni"));

                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "link.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Error);
                Check.Equal(source, await File.ReadAllTextAsync(decoy, cancellationToken).ConfigureAwait(false), "decoy unchanged");
                Check.Equal("fn main() {}\n", await File.ReadAllTextAsync(target, cancellationToken).ConfigureAwait(false), "target formatted");
            }),
            ("fmt keeps working in a folder missing read or write access", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("fmt-folder-permissions");
                string folder = Path.Combine(kit.Folder, "nested");
                Directory.CreateDirectory(folder);
                string relative = Path.Combine("nested", "a.agni");
                foreach (UnixFileMode missing in new[] { UnixFileMode.UserRead, UnixFileMode.UserWrite })
                {
                    string target = await kit.WriteAsync(relative, "fn  main() {}\n", cancellationToken).ConfigureAwait(false);
                    UnixFileMode original = File.GetUnixFileMode(folder);
                    try
                    {
                        File.SetUnixFileMode(folder, (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) & ~missing);
                        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", relative).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, result.Error);
                        Check.Equal("fn main() {}\n", await File.ReadAllTextAsync(target, cancellationToken).ConfigureAwait(false), "target formatted");
                    }
                    finally
                    {
                        File.SetUnixFileMode(folder, original);
                    }
                }
            }),
            ("fmt check quotes a file name with spaces", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-space");
                await kit.WriteAsync("with space.agni", "fn  main() {}\n", cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "with space.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "layout exit code");
                Check.Contains("Run 'agni fmt \"with space.agni\"'", result.Error);
            }),
            ("fmt of a file already in layout changes nothing", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-same");
                string path = await kit.CopySampleAsync("cli-hello.agni", cancellationToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                DateTime written = File.GetLastWriteTimeUtc(path);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "cli-hello.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code");
                Check.Equal("cli-hello.agni is already in the standard layout.\n", result.Output, "standard output");
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(before.AsSpan().SequenceEqual(after), "same bytes");
                Check.Equal(written, File.GetLastWriteTimeUtc(path), "file not rewritten");
            }),
            ("fmt keeps a one-line value if at the end of an else", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-else-value");
                const string source = "fn choose(a: Bool, b: Bool) -> Int {\n    if a {\n        1\n    } else {\n        if b { 2 } else { 3 }\n    }\n}\n";
                string path = await kit.WriteAsync("choose.agni", source.Replace("{ 2 }", "{2}", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
                ProcessResult rewrite = await kit.AgniAsync(cancellationToken, "fmt", "choose.agni").ConfigureAwait(false);
                Check.Equal(0, rewrite.ExitCode, rewrite.Error);
                Check.Equal(source, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "formatted text");
                ProcessResult check = await kit.AgniAsync(cancellationToken, "fmt", "--check", "choose.agni").ConfigureAwait(false);
                Check.Equal(0, check.ExitCode, check.Error);
            }),
            ("fmt removes a byte order mark", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-bom");
                string path = Path.Combine(kit.Folder, "marked.agni");
                byte[] body = "fn main() {\n    print(\"x\")\n}\n"u8.ToArray();
                await File.WriteAllBytesAsync(path, [0xEF, 0xBB, 0xBF, .. body], cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "marked.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code");
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(body.AsSpan().SequenceEqual(after), "mark removed, text kept");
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

    private static async Task Fmt_reports_syntax_errors_in_text_and_json(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("fmt leaves a broken file alone and says why", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-broken");
                string path = await kit.CopySampleAsync("cli-broken.agni", cancellationToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "cli-broken.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Output, "standard output");
                Check.Contains("cli-broken.agni was not formatted. The file has 1 syntax error (first: AGNI1103 at line 3:", result.Error);
                byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                Check.True(before.AsSpan().SequenceEqual(after), "same bytes");
            }),
            ("fmt in json says whether the file changed", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("fmt-json");
                await kit.WriteAsync("tidy.agni", "fn   main( ){\nprint(\"x\")\n}\n", cancellationToken).ConfigureAwait(false);
                await kit.CopySampleAsync("cli-broken.agni", cancellationToken).ConfigureAwait(false);

                ProcessResult first = await kit.AgniAsync(cancellationToken, "fmt", "tidy.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, first.ExitCode, "first exit code");
                using (JsonDocument doc = JsonDocument.Parse(first.Output))
                {
                    Check.Equal("fmt", doc.RootElement.GetProperty("command").GetString(), "command");
                    Check.Equal("formatted", doc.RootElement.GetProperty("status").GetString(), "first status");
                    Check.True(doc.RootElement.GetProperty("changed").GetBoolean(), "first run changed the file");
                }

                ProcessResult second = await kit.AgniAsync(cancellationToken, "fmt", "tidy.agni", "--json").ConfigureAwait(false);
                using (JsonDocument doc = JsonDocument.Parse(second.Output))
                {
                    Check.Equal("unchanged", doc.RootElement.GetProperty("status").GetString(), "second status");
                    Check.True(!doc.RootElement.GetProperty("changed").GetBoolean(), "second run changed nothing");
                }

                ProcessResult broken = await kit.AgniAsync(cancellationToken, "fmt", "cli-broken.agni", "--json").ConfigureAwait(false);
                Check.Equal(1, broken.ExitCode, "broken exit code");
                using (JsonDocument doc = JsonDocument.Parse(broken.Output))
                {
                    Check.Equal("not-formatted", doc.RootElement.GetProperty("status").GetString(), "broken status");
                    Check.Contains("syntax error", doc.RootElement.GetProperty("reason").GetString()!);
                }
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
}
