using Agni.Cli;
using Agni.TestRunner;
using static Agni.Tests.Editing.EditKit;

namespace Agni.Tests.Editing;

internal static class Review21FoundTests
{
    private const string Empty = "fn f() {}\n";
    private const string Promise = "fn f()\n    ensures true\n{}\n";

    [Test(FullGate = true)]
    private static Task Rename_local_respects_other_bindings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("quantifier", Rename_keeps_the_quantified_use_bound_to_its_quantifier),
                ("top-level function", Rename_keeps_a_call_to_the_same_named_top_level_function),
                ("named argument", Rename_can_use_the_spelling_of_a_named_argument),
            ], cancellationToken);

    private static async Task Rename_keeps_the_quantified_use_bound_to_its_quantifier(CancellationToken cancellationToken)
    {
        const string Before = "fn f(xs: List<Int>) {\n    let x = 1\n    for i in 0..1\n"
            + "        invariant forall x in xs: x > 0\n    {}\n    print(\"{x}\")\n}\n";
        string expected = Before.Replace("let x", "let y", StringComparison.Ordinal)
            .Replace("{x}", "{y}", StringComparison.Ordinal);
        Edited(await EditTextAsync("review21-quantifier", Before, cancellationToken,
            "rename-local", "--fn", "f", "--name", "x", "--to", "y").ConfigureAwait(false), expected);
    }

    private static async Task Rename_keeps_a_call_to_the_same_named_top_level_function(CancellationToken cancellationToken)
    {
        const string Before = "fn x() -> Int {\n    return 1\n}\n\nfn f() {\n    print(\"{x()}\")\n"
            + "    let x = 2\n    print(\"{x}\")\n}\n";
        string expected = Before.Replace("let x", "let y", StringComparison.Ordinal)
            .Replace("{x}", "{y}", StringComparison.Ordinal);
        Edited(await EditTextAsync("review21-callee", Before, cancellationToken,
            "rename-local", "--fn", "f", "--name", "x", "--to", "y").ConfigureAwait(false), expected);
    }

    private static async Task Rename_can_use_the_spelling_of_a_named_argument(CancellationToken cancellationToken)
    {
        const string Before = "fn show(x: Int) {\n    print(\"{x}\")\n}\n\n"
            + "fn f() {\n    let z = 1\n    show(x: z)\n}\n";
        string expected = Before.Replace("let z", "let x", StringComparison.Ordinal)
            .Replace("x: z", "x: x", StringComparison.Ordinal);
        Edited(await EditTextAsync("review21-label", Before, cancellationToken,
            "rename-local", "--fn", "f", "--name", "z", "--to", "x").ConfigureAwait(false), expected);
    }

    [Test(FullGate = true)]
    private static Task Inline_promise_edits_handle_end_of_line_notes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("remove", Remove_inline_promise_removes_its_end_of_line_note),
                ("replace", Replace_line_keeps_the_existing_note_distinct_from_the_new_note),
            ], cancellationToken);

    private static async Task Remove_inline_promise_removes_its_end_of_line_note(CancellationToken cancellationToken)
    {
        string before = "fn f() ensures true " + new string('/', 2) + " old\n{}\n";
        Edited(await EditTextAsync("review21-inline-note", before, cancellationToken,
            "remove-line", "--fn", "f", "--line", "1").ConfigureAwait(false), Empty);
    }

    private static async Task Replace_line_keeps_the_existing_note_distinct_from_the_new_note(CancellationToken cancellationToken)
    {
        string mark = new('/', 2);
        string before = $"fn f()\n    ensures true {mark} old\n{{}}\n";
        string expected = $"fn f()\n    ensures 1 == 1 {mark} new\n    {mark} old\n{{}}\n";
        Edited(await EditTextAsync("review21-replace-note", before, cancellationToken,
            "replace-line", "--fn", "f", "--line", "1", "--text", $"ensures 1 == 1 {mark} new").ConfigureAwait(false), expected);
    }

    [Test(FullGate = true)]
    private static Task Edits_accept_trailing_commas_removed_by_formatting(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("add line", Add_line_accepts_a_trailing_comma_that_the_formatter_removes),
                ("replace body", Replace_body_accepts_a_trailing_comma_that_the_formatter_removes),
                ("insert function", Insert_function_accepts_a_trailing_comma_that_the_formatter_removes),
            ], cancellationToken);

    private static async Task Add_line_accepts_a_trailing_comma_that_the_formatter_removes(CancellationToken cancellationToken)
    {
        Edited(await EditTextAsync("review21-line-comma", Empty, cancellationToken,
            "add-line", "--fn", "f", "--text", "ensures [1,].length == 1").ConfigureAwait(false),
            "fn f()\n    ensures [1].length == 1\n{}\n");
    }

    private static async Task Replace_body_accepts_a_trailing_comma_that_the_formatter_removes(CancellationToken cancellationToken)
    {
        Edited(await EditTextAsync("review21-body-comma", Empty, cancellationToken,
            "replace-body", "--fn", "f", "--text", "{\n    print(\"{[1,].length}\")\n}").ConfigureAwait(false),
            "fn f() {\n    print(\"{[1].length}\")\n}\n");
    }

    private static async Task Insert_function_accepts_a_trailing_comma_that_the_formatter_removes(CancellationToken cancellationToken)
    {
        Edited(await EditTextAsync("review21-function-comma", Empty, cancellationToken,
            "insert-function", "--text", "fn g(n: Int,) {}").ConfigureAwait(false),
            Empty + "\nfn g(n: Int) {}\n");
    }

    [Test(FullGate = true)]
    private static Task Malformed_json_edit_instructions_are_usage_errors(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("duplicate names", Duplicate_json_edit_names_are_a_usage_error),
                ("fractional line number", A_fractional_json_line_number_is_a_usage_error),
                ("unpaired surrogate", An_unpaired_surrogate_in_json_is_a_usage_error),
            ], cancellationToken);

    private static async Task Duplicate_json_edit_names_are_a_usage_error(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("review21-duplicate-edit", Empty, cancellationToken,
            "--instruction", """{"edit":"remove-line","edit":"insert-function","text":"fn g() {}"}""").ConfigureAwait(false);
        run.Unchanged();
        Check.Equal(ExitCodes.Usage, run.Code, run.Error + run.Output);
    }

    private static async Task A_fractional_json_line_number_is_a_usage_error(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("review21-json-fraction", Promise, cancellationToken,
            "--instruction", """{"edit":"remove-line","fn":"f","line":1.5}""").ConfigureAwait(false);
        run.Unchanged();
        Check.Equal(ExitCodes.Usage, run.Code, run.Error + run.Output);
    }

    private static async Task An_unpaired_surrogate_in_json_is_a_usage_error(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("review21-json-surrogate", Promise, cancellationToken,
            "--instruction", """{"edit":"remove-line","fn":"\uD800","line":1}""").ConfigureAwait(false);
        run.Unchanged();
        Check.Equal(ExitCodes.Usage, run.Code, run.Error + run.Output);
    }

    [Test(FullGate = true)]
    private static async Task An_edit_that_leaves_check_errors_is_refused(CancellationToken cancellationToken)
    {
        const string Before = "fn f() {\n    print(missing)\n}\n\nfn g() {}\n";
        EditRun run = await EditTextAsync("review21-retained-errors", Before, cancellationToken,
            "replace-body", "--fn", "g", "--text", "{\n    print(\"ok\")\n}").ConfigureAwait(false);
        run.Refused("AGNI3383");
        Check.Contains("would leave errors that agni check would report, so it was not made: AGNI", run.Error);
    }

    [Test(FullGate = true)]
    private static Task Approval_lock_errors_are_reported_during_edits(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unreadable baseline", A_promise_change_is_refused_when_the_approval_baseline_is_unreadable),
                ("changed type rule", An_edit_in_a_file_with_a_changed_type_rule_reports_the_same_lock_error_as_check),
            ], cancellationToken);

    private static async Task A_promise_change_is_refused_when_the_approval_baseline_is_unreadable(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("review21-unreadable-lock"), Promise, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".baseline.json"), "{", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, Promise.Replace("true", "false", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        (int code, _, string error) = await AgniAsync(cancellationToken, "check", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, code, error);
        Check.Contains("AGNI3046", error);
        await File.WriteAllTextAsync(path, Promise, cancellationToken).ConfigureAwait(false);
        EditRun run = await EditAsync(path, cancellationToken, "replace-line", "--fn", "f", "--line", "1",
            "--text", "ensures false").ConfigureAwait(false);
        run.Refused("AGNI3046");
    }

    private static async Task An_edit_in_a_file_with_a_changed_type_rule_reports_the_same_lock_error_as_check(CancellationToken cancellationToken)
    {
        const string Approved = "type Percent = Int where value >= 0 and value <= 100\n\n" + Promise;
        string before = Approved.Replace("<= 100", "<= 200", StringComparison.Ordinal);
        const string Body = "{\n    print(\"ok\")\n}";
        string path = await WriteAsync(Folder("review21-type-lock"), Approved, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, before.Replace("{}", Body, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        (int code, _, string error) = await AgniAsync(cancellationToken, "check", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, code, error);
        Check.Contains("AGNI3040", error);
        await File.WriteAllTextAsync(path, before, cancellationToken).ConfigureAwait(false);
        EditRun run = await EditAsync(path, cancellationToken, "replace-body", "--fn", "f", "--text", Body).ConfigureAwait(false);
        run.Refused("AGNI3040");
    }

    [Test(FullGate = true)]
    private static async Task Dry_run_shows_when_formatting_adds_the_final_newline(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("review21-dry-newline", Promise.TrimEnd('\n'), cancellationToken,
            "replace-line", "--fn", "f", "--line", "1", "--text", "ensures true", "--dry-run", "--json").ConfigureAwait(false);
        run.Unchanged();
        Check.Equal(ExitCodes.Success, run.Code, run.Error);
        Check.Contains("No newline at end of file", run.Json().GetProperty("diff").GetString()!);
    }
}
