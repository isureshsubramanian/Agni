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
            ("promise edits", Promise_edits_and_removals_invalidate_example_ids),
            ("renamed function", Renaming_a_function_does_not_silently_reuse_examples),
            ("saved decisions after promise edits", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("f40-id-saved-promise-edits");
                string baseProgram = Intent("Scores a flag.")
                    + "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return 2\n    }\n    return 1\n}\n";
                await kit.WriteAsync("probe.agni", baseProgram, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--approve").ConfigureAwait(false)).ExitCode, "approve base");
                string first = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
                string second = await FullIdAsync(kit, "probe.agni", "score-2", cancellationToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", first + "=yes").ConfigureAwait(false)).ExitCode, "save yes");
                Check.Equal(1, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", second + "=no").ConfigureAwait(false)).ExitCode, "save no");
                string withSavedYes = await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false);
                Check.Contains("test \"score approved example 1\"", withSavedYes);
                ProcessResult beforeEdit = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--examples").ConfigureAwait(false);
                Check.Contains("Result: 2 examples, 1 approved, 1 flagged, 0 waiting for an answer; 0 approved examples failing", beforeEdit.Output);

                string changed = withSavedYes.Replace("ensures result >= 0", "ensures result > 0", StringComparison.Ordinal);
                await kit.WriteAsync("probe.agni", changed, cancellationToken).ConfigureAwait(false);
                ProcessResult afterChange = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--examples").ConfigureAwait(false);
                Check.Equal(0, afterChange.ExitCode, "listed after promise change: " + afterChange.Error);
                Check.DoesNotContain("APPROVED", afterChange.Output);
                Check.DoesNotContain("FLAGGED", afterChange.Output);
                Check.Contains("Result: 2 examples, 0 approved, 0 flagged, 2 waiting for an answer; 0 approved examples failing", afterChange.Output);
                Check.Contains("test \"score approved example 1\"", await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false));

                string added = withSavedYes.Replace("    ensures result >= 0\n", "    ensures result >= 0\n    ensures result <= 2\n", StringComparison.Ordinal);
                await kit.WriteAsync("probe.agni", added, cancellationToken).ConfigureAwait(false);
                ProcessResult afterAdd = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--examples").ConfigureAwait(false);
                Check.Equal(0, afterAdd.ExitCode, "listed after promise addition: " + afterAdd.Error);
                Check.DoesNotContain("APPROVED", afterAdd.Output);
                Check.DoesNotContain("FLAGGED", afterAdd.Output);
                Check.Contains("Result: 2 examples, 0 approved, 0 flagged, 2 waiting for an answer; 0 approved examples failing", afterAdd.Output);

                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--approve").ConfigureAwait(false)).ExitCode, "approve two ensures");
                string twoFirst = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
                string twoSecond = await FullIdAsync(kit, "probe.agni", "score-2", cancellationToken).ConfigureAwait(false);
                ProcessResult secondYes = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", twoFirst + "=yes").ConfigureAwait(false);
                Check.Equal(0, secondYes.ExitCode, "save second yes: " + secondYes.Output + secondYes.Error);
                Check.Equal(1, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", twoSecond + "=no").ConfigureAwait(false)).ExitCode, "save second no");
                string withTwoSaved = await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false);
                string removedOne = withTwoSaved.Replace("    ensures result >= 0\n", string.Empty, StringComparison.Ordinal);
                await kit.WriteAsync("probe.agni", removedOne, cancellationToken).ConfigureAwait(false);
                ProcessResult afterRemoveOne = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--examples").ConfigureAwait(false);
                Check.Equal(0, afterRemoveOne.ExitCode, "listed after removing one of two ensures: " + afterRemoveOne.Error);
                Check.DoesNotContain("APPROVED", afterRemoveOne.Output);
                Check.DoesNotContain("FLAGGED", afterRemoveOne.Output);
                Check.Contains("Result: 2 examples, 0 approved, 0 flagged, 2 waiting for an answer; 0 approved examples failing", afterRemoveOne.Output);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "test", "probe.agni").ConfigureAwait(false)).ExitCode, "preserved regression tests still run");
            }),
            ("unanswered pre-baseline rename", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("f40-id-unanswered-rename");
                string source = Intent("Scores a flag.")
                    + "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return 2\n    }\n    return 1\n}\n";
                await kit.WriteAsync("probe.agni", source, cancellationToken).ConfigureAwait(false);
                string oldId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
                string renamed = source.Replace("fn score(", "fn score_reading(", StringComparison.Ordinal);
                await kit.WriteAsync("probe.agni", renamed, cancellationToken).ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", oldId + "=yes").ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, "unanswered rename returns changed-example failure, not usage exit 2");
                Check.Contains("error AGNI3081", refused.Error);
                Check.Equal(renamed, await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false), "file untouched");
            }),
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

    private static async Task Promise_edits_and_removals_invalidate_example_ids(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-promise-edits");
        string source = Intent("Scores a byte reading.") + "pub fn score(reading: Byte) -> Int\n    ensures result >= 0\n{\n    return 1\n}\n";
        await kit.WriteAsync("probe.agni", source, cancellationToken).ConfigureAwait(false);
        string oldId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);

        string changedPromise = source.Replace("ensures result >= 0", "ensures result > 0", StringComparison.Ordinal);
        await kit.WriteAsync("probe.agni", changedPromise, cancellationToken).ConfigureAwait(false);
        string newId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
        Check.True(!string.Equals(oldId, newId, StringComparison.Ordinal), "promise edit changes fingerprint");
        ProcessResult staleChanged = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", oldId + "=yes").ConfigureAwait(false);
        Check.Equal(1, staleChanged.ExitCode, "stale after promise edit");
        Check.Contains("error AGNI3081", staleChanged.Error);

        string removedPromise = source.Replace("    ensures result >= 0\n", string.Empty, StringComparison.Ordinal);
        await kit.WriteAsync("probe.agni", removedPromise, cancellationToken).ConfigureAwait(false);
        ProcessResult staleRemoved = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", oldId + "=yes").ConfigureAwait(false);
        Check.Equal(1, staleRemoved.ExitCode, "stale after promise removal");
        Check.Contains("error AGNI3081", staleRemoved.Error);
    }

    private static async Task Renaming_a_function_does_not_silently_reuse_examples(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-id-rename-fn");
        string source = Intent("Scores a flag.") + "pub fn score(reading: Bool) -> Int\n    ensures result >= 0\n{\n    if reading {\n        return 1\n    }\n    return 0\n}\n";
        await kit.WriteAsync("probe.agni", source, cancellationToken).ConfigureAwait(false);
        string firstId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
        string secondId = await FullIdAsync(kit, "probe.agni", "score-2", cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", firstId + "=yes").ConfigureAwait(false)).ExitCode, "saved");
        string withTest = await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false);

        string renamed = withTest
            .Replace("pub fn score(", "pub fn score_reading(", StringComparison.Ordinal)
            .Replace("assert score(", "assert score_reading(", StringComparison.Ordinal);
        await kit.WriteAsync("probe.agni", renamed, cancellationToken).ConfigureAwait(false);
        ProcessResult listed = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--examples").ConfigureAwait(false);
        Check.Equal(0, listed.ExitCode, "listed after rename");
        Check.DoesNotContain("APPROVED", listed.Output);
        Check.Contains("Result: 2 examples, 0 approved, 0 flagged, 2 waiting for an answer;", listed.Output);

        ProcessResult staleOld = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", secondId + "=yes").ConfigureAwait(false);
        Check.Equal(1, staleOld.ExitCode, "old function id refused with AGNI3081");
        Check.Contains("error AGNI3081", staleOld.Error);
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
            ("locked promise refuses fresh answer", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("f40-id-locked-fresh-answer");
                string source = Intent("Scores a flag.")
                    + "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return 2\n    }\n    return 1\n}\n";
                await kit.WriteAsync("probe.agni", source, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--approve").ConfigureAwait(false)).ExitCode, "approved");
                string baselinePath = Path.Combine(kit.Folder, "probe.baseline.json");
                string baselineBefore = await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false);

                string edited = source.Replace("    ensures result >= 0\n", "    ensures result >= 0\n    ensures result <= 2\n", StringComparison.Ordinal);
                await kit.WriteAsync("probe.agni", edited, cancellationToken).ConfigureAwait(false);
                ProcessResult checkRefused = await kit.AgniAsync(cancellationToken, "check", "probe.agni").ConfigureAwait(false);
                Check.Equal(1, checkRefused.ExitCode, "lock refuses added promise");
                Check.Contains("AGNI3041", checkRefused.Error);

                string freshId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
                ProcessResult answerYes = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", freshId + "=yes").ConfigureAwait(false);
                Check.Equal(1, answerYes.ExitCode, "fresh yes refused while lock fails");
                Check.Contains("AGNI3041", answerYes.Error);
                Check.Equal(edited, await ReadAsync(kit, "probe.agni", cancellationToken).ConfigureAwait(false), "source untouched");

                ProcessResult answerNo = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", freshId + "=no", "--json").ConfigureAwait(false);
                Check.Equal(1, answerNo.ExitCode, "fresh no refused while lock fails");
                using var doc = System.Text.Json.JsonDocument.Parse(answerNo.Output);
                Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "status errors");
                Check.Equal("AGNI3041", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "lock code");
                Check.Equal(baselineBefore, await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false), "baseline untouched");
            }),
            ("unreadable or unwritable baseline coded error", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("f40-id-unreadable-baseline");
                string source = Intent("Scores a flag.")
                    + "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return 2\n    }\n    return 1\n}\n";
                await kit.WriteAsync("probe.agni", source, cancellationToken).ConfigureAwait(false);
                string validId = await FullIdAsync(kit, "probe.agni", "score-1", cancellationToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--approve").ConfigureAwait(false)).ExitCode, "approved");
                string baselinePath = Path.Combine(kit.Folder, "probe.baseline.json");
                string baselineBefore = await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false);
                try
                {
                    File.SetUnixFileMode(baselinePath, UnixFileMode.None);
                    ProcessResult stale = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", "score-1-0000=yes").ConfigureAwait(false);
                    Check.Equal(1, stale.ExitCode, "coded baseline read failure, not internal error 70");
                    Check.Contains("error AGNI3046", stale.Error);
                    Check.DoesNotContain("internal error", stale.Error);

                    ProcessResult fresh = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", validId + "=yes").ConfigureAwait(false);
                    Check.Equal(1, fresh.ExitCode, "coded baseline read failure on normal answer");
                    Check.Contains("error AGNI3046", fresh.Error);

                    File.SetUnixFileMode(baselinePath, UnixFileMode.UserRead);
                    ProcessResult unwritableNo = await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--answer", validId + "=no").ConfigureAwait(false);
                    Check.Equal(1, unwritableNo.ExitCode, "coded baseline write failure on no answer");
                    Check.Contains("error AGNI3046", unwritableNo.Error);
                    Check.DoesNotContain("internal error", unwritableNo.Error);
                }
                finally
                {
                    File.SetUnixFileMode(baselinePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                Check.Equal(baselineBefore, await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false), "read-only baseline not replaced");
            }),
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
        Check.Contains("FLAGGED", answer.Output);
        Check.True(File.Exists(Path.Combine(kit.Folder, "examples-weak.baseline.json")), "a no creates a baseline");
        ProcessResult check = await kit.AgniAsync(cancellationToken, "check", FileName).ConfigureAwait(false);
        Check.Equal(0, check.ExitCode, check.Error);
        Check.Contains("answered no", check.Error);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", FileName).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, audit.Output);
        Check.Contains("answered no", audit.Output + audit.Error);
        await kit.AgniAsync(cancellationToken, "contracts", FileName, "--answer", id + "=yes").ConfigureAwait(false);
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "audit", FileName).ConfigureAwait(false)).ExitCode, "yes resolves no");
        await kit.WriteAsync(FileName, source, cancellationToken).ConfigureAwait(false);
        ProcessResult deleted = await kit.AgniAsync(cancellationToken, "check", FileName).ConfigureAwait(false);
        Check.Equal(1, deleted.ExitCode, "deleting the saved test breaks approval");
        Check.Contains("approved example", deleted.Error);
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
