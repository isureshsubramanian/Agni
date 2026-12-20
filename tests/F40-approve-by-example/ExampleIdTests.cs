using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Examples;

internal static class ExampleIdTests
{
    private const string FileName = "examples-weak.agni";
    [Test]
    private static async Task Example_ids_are_stable_and_match_across_formats(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("repeatability", Stable_ids),
            ("hex suffix", Four_hex_digits),
            ("text and JSON", Text_and_json_agree),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Stable_ids(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Stable_ids");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        Check.Equal(id, await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false), "stable");
    }

    private static async Task Four_hex_digits(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Four_hex_digits");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        Check.True(id[^4..].All(static c => char.IsAsciiHexDigitLower(c)), "hex");
    }

    private static async Task Text_and_json_agree(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Text_and_json_agree");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        var shown = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--examples").ConfigureAwait(false);
        Check.Contains(id, shown.Output);
    }

    [Test]
    private static async Task Stale_example_answers_are_refused(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("text", Stale_answer_refused),
            ("JSON", Stale_answer_has_its_own_code_and_status_errors),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Stale_answer_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Stale_answer_refused");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(FileName, source.Replace("return quantity + price", "return quantity * price", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        var answer = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=yes").ConfigureAwait(false);
        Check.Equal(1, answer.ExitCode, "stale refused");
        Check.Contains("case changed", answer.Error);
        Check.Contains("error AGNI3081", answer.Error);
        Check.Equal(source.Replace("return quantity + price", "return quantity * price", StringComparison.Ordinal), await ReadAsync(kit, FileName, cancellationToken).ConfigureAwait(false), "nothing saved");
    }

    private static async Task Stale_answer_has_its_own_code_and_status_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Stale_answer_has_its_own_code");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        string changed = source.Replace("return quantity + price", "return quantity * price", StringComparison.Ordinal);
        await kit.WriteAsync(FileName, changed, cancellationToken).ConfigureAwait(false);
        var answer = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=yes", "--json").ConfigureAwait(false);
        Check.Equal(1, answer.ExitCode, "stale refused");
        using var doc = System.Text.Json.JsonDocument.Parse(answer.Output);
        Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "status");
        var diagnostics = doc.RootElement.GetProperty("diagnostics");
        Check.Equal(1, diagnostics.GetArrayLength(), "one diagnostic");
        Check.Equal("AGNI3081", diagnostics[0].GetProperty("code").GetString(), "own code");
        Check.Contains(id, diagnostics[0].GetProperty("message").GetString() ?? string.Empty);
        Check.Contains("Run --examples again", diagnostics[0].GetProperty("message").GetString() ?? string.Empty);
        Check.Equal(changed, await ReadAsync(kit, FileName, cancellationToken).ConfigureAwait(false), "nothing saved");
    }

    [Test]
    private static async Task Bare_example_ids_are_usage_errors(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("text", Bare_id_refused),
            ("JSON", Bare_id_usage_error_in_json),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Bare_id_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Bare_id_refused");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        var answer = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", "total_cents-1=yes").ConfigureAwait(false);
        Check.Equal(2, answer.ExitCode, "full id required");
        Check.Contains("fingerprint", answer.Error);
        Check.Contains("total-1-a3f9", answer.Error);
        Check.True(!answer.Error.Contains("AGNI3081", StringComparison.Ordinal), "not the changed-example code");
        Check.Equal(source, await ReadAsync(kit, FileName, cancellationToken).ConfigureAwait(false), "nothing saved");
    }

    private static async Task Bare_id_usage_error_in_json(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Bare_id_usage_error_in_json");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        var answer = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", "total_cents-1=yes", "--json").ConfigureAwait(false);
        Check.Equal(2, answer.ExitCode, "usage exit");
        Check.Contains("total-1-a3f9", answer.Output);
        Check.True(!answer.Output.Contains("AGNI3081", StringComparison.Ordinal), "not the changed-example code");
    }

    [Test]
    private static async Task Disagreements_follow_the_approval_baseline(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("no baseline", No_without_baseline),
            ("saved disagreement", No_remembered),
            ("renewed approval", Approve_preserves_no),
            ("changed result", Changed_result_asked_again),
            ("repeated disagreement", Repeated_no_not_duplicated),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task No_without_baseline(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-No_without_baseline");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        var answer = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        Check.Contains("not remembered until the file is approved", answer.Output);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "examples-weak.baseline.json")), "no baseline created");
    }

    private static async Task No_remembered(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-No_remembered");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        var shown = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--examples").ConfigureAwait(false);
        Check.Contains("1 flagged, 2 waiting", shown.Output);
        Check.Contains("FLAGGED", shown.Output);
    }

    private static async Task Approve_preserves_no(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Approve_preserves_no");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        var shown = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--examples").ConfigureAwait(false);
        Check.Contains("1 flagged, 2 waiting", shown.Output);
        Check.Contains("FLAGGED", shown.Output);
    }

    private static async Task Changed_result_asked_again(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Changed_result_asked_again");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        await kit.WriteAsync(FileName, source.Replace("return quantity + price", "return quantity * price", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        var shown = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--examples").ConfigureAwait(false);
        Check.Contains("0 flagged, 3 waiting", shown.Output);
    }

    private static async Task Repeated_no_not_duplicated(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-Repeated_no_not_duplicated");
        string source = await CopySampleAsync(kit, FileName, cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, FileName, "total_cents-1", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=no").ConfigureAwait(false);
        var shown = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--examples").ConfigureAwait(false);
        Check.Contains("1 flagged, 2 waiting", shown.Output);
        Check.Contains("FLAGGED", shown.Output);
    }
}
