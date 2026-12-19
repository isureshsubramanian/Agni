using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Review11FoundTests
{
    [Test(FullGate = true)]
    private static Task Invalid_utf8_and_read_only_format_inputs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("invalid utf8 is refused", Invalid_utf8_is_refused),
                ("invalid utf8 format preserves bytes", Invalid_utf8_format_preserves_bytes),
                ("read only formatting is a usage error", Read_only_formatting_is_a_usage_error),
                ("read only format keeps source", Read_only_format_keeps_source),
            ],
            cancellationToken);

    private static async Task Invalid_utf8_is_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-utf8");
        string path = await kit.WriteAsync("input.agni", "fn main() {\n    print(\"X\")\n}\n", cancellationToken).ConfigureAwait(false);
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        bytes[Array.IndexOf(bytes, (byte)'X')] = 255;
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", path, "--json").ConfigureAwait(false);
        Check.True(result.ExitCode is 1 or 2, "Invalid UTF-8 must be refused, not silently replaced.");
    }

    private static async Task Read_only_formatting_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-readonly");
        string path = await kit.WriteAsync("input.agni", "fn main() {\n print(\"ok\")\n}\n", cancellationToken).ConfigureAwait(false);
        FileAttributes attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", path, "--json").ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, "An unwritable input is not an internal compiler error.");
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    }

    internal static async Task Formatter_errors_have_structured_diagnostics(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-json");
        string path = await kit.WriteAsync("input.agni", "fn main() {\n let a =\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", path, "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        Check.True(document.RootElement.TryGetProperty("diagnostics", out JsonElement diagnostics), "Syntax errors need the common diagnostics field.");
        Check.Equal(1, diagnostics.GetArrayLength());
    }

    private static async Task Invalid_utf8_format_preserves_bytes(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-invalid-format");
        string path = await kit.WriteAsync("input.agni", "", cancellationToken).ConfigureAwait(false);
        byte[] bytes = [0xEF, 0xBB, 0xBF, 0xC3];
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", path, "--json").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode);
        byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(bytes.SequenceEqual(after), "Invalid bytes must remain untouched.");
    }

    internal static async Task Format_check_errors_have_codes(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-check-json");
        string path = await kit.WriteAsync("input.agni", "fn main() {\n let b =\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", path, "--check", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        Check.Equal("AGNI1104", document.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    private static async Task Read_only_format_keeps_source(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review11-preserve");
        const string source = "fn main() {\n  print(\"hi\")\n}\n";
        string path = await kit.WriteAsync("input.agni", source, cancellationToken).ConfigureAwait(false);
        FileAttributes attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", path).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode);
            Check.Equal(source, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    }
}
