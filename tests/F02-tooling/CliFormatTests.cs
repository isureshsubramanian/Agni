using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class CliFormatTests
{
    [Test(Smoke = true)]
    private static async Task Fmt_rewrites_a_messy_file_in_the_standard_layout(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("fmt-messy");
        string path = await kit.CopySampleAsync("formatter-messy-basic.agni", cancellationToken).ConfigureAwait(false);
        string expected = await File.ReadAllTextAsync(CliKit.SamplePath("formatter-messy-basic.expected.agni"), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "formatter-messy-basic.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal("Formatted formatter-messy-basic.agni.\n", result.Output, "standard output");
        Check.Equal(expected, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "file text");
    }

    [Test]
    private static async Task Fmt_of_a_file_already_in_layout_changes_nothing(CancellationToken cancellationToken)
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
    }

    [Test(Smoke = true)]
    private static async Task Fmt_leaves_a_broken_file_alone_and_says_why(CancellationToken cancellationToken)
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
    }

    [Test]
    private static async Task Fmt_in_json_says_whether_the_file_changed(CancellationToken cancellationToken)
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
    }

    [Test]
    private static async Task Fmt_removes_a_byte_order_mark(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("fmt-bom");
        string path = Path.Combine(kit.Folder, "marked.agni");
        byte[] body = "fn main() {\n    print(\"x\")\n}\n"u8.ToArray();
        await File.WriteAllBytesAsync(path, [0xEF, 0xBB, 0xBF, .. body], cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "marked.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(body.AsSpan().SequenceEqual(after), "mark removed, text kept");
    }
}
