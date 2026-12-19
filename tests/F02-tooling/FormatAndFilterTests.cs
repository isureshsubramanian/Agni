using System.Text.Json;
using Agni.Tests.InLanguageTests;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class FormatAndFilterTests
{
    [Test]
    private static async Task CrLf_kept(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {}\r\n", "fn main() {}\r\n");
    }

    [Test]
    private static async Task Lf_kept(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {}\n", "fn main() {}\n");
    }

    [Test]
    private static async Task Mixed_majority_crlf(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {\r\n    return\r\n}\r\n", "fn main() {\r\nreturn\n}\r\n");
    }

    [Test]
    private static async Task Mixed_tie_lf(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {\n    return\n}\n", "fn main() {\r\nreturn\n}");
    }

    [Test]
    private static async Task Mixed_majority_lf(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {\n    return\n}\n", "fn main() {\nreturn\r\n}\n");
    }

    [Test]
    private static async Task Comments_preserve_other_whitespace(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        FormatterKit.Same("fn main() {} //  keep\ttext\u00a0\n", "fn main() {} //  keep\ttext\u00a0 \t\n");
    }

    [Test]
    private static async Task Formatting_is_idempotent(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        string once = FormatterKit.Format("fn main(){\r\nreturn\r\n}\n");
        FormatterKit.Same(once, once);
    }

    [Test]
    private static async Task Check_preserves_crlf(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("crlf-check");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "input.agni"), "fn main() {}\r\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "input.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error);
    }

    [Test]
    private static async Task Missing_filter_lists_twenty_names(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("missing-list");
        string source = string.Join("\n", Enumerable.Range(0, 23).Select(i => $"test \"case{i}\" {{ assert true }}"));
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "input.agni"), source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "input.agni", "missing").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Error);
        Check.Contains("missing", result.Error);
        Check.Contains("case0", result.Error);
        Check.Contains("case19", result.Error);
        Check.Contains("and 3 more", result.Error);
        Check.True(!result.Error.Contains("case20", StringComparison.Ordinal), "list bounded");
    }

    [Test]
    private static async Task Empty_file_filter_json_and_unfiltered_success(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("empty-filter");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "input.agni"), "fn main() {}", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "input.agni", "missing", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Output);
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("no-match", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(2, doc.RootElement.GetProperty("code").GetInt32(), "usage code");
        Check.Contains("missing", doc.RootElement.GetProperty("message").GetString()!);
        Check.Contains("(none)", doc.RootElement.GetProperty("message").GetString()!);
        ProcessResult empty = await kit.AgniAsync(cancellationToken, "test", "input.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, empty.ExitCode, empty.Output);
        using JsonDocument success = JsonDocument.Parse(empty.Output);
        Check.Equal("no-tests", success.RootElement.GetProperty("status").GetString(), "status");
    }
}
