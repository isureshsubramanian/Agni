using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;
using static Agni.Tests.Editing.EditKit;

namespace Agni.Tests.Editing;

internal static class EditRefuseTests
{
    private const string Lemma = "\nlemma add_zero(n: Int)\n    ensures n + 0 == n\n{}\n";

    [Test(Smoke = true)]
    private static Task Locked_promise_edits_are_refused(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("replacement", A_changed_promise_in_a_locked_file_is_refused_with_the_lock_code_and_a_plain_reason),
                ("addition and removal", A_new_or_removed_promise_in_a_locked_file_is_refused),
                ("file with errors", A_locked_promise_cannot_be_edited_while_the_file_has_errors),
            ], cancellationToken);

    private static async Task A_changed_promise_in_a_locked_file_is_refused_with_the_lock_code_and_a_plain_reason(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("lock-changed"), Clamp, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        EditRun run = await EditAsync(path, cancellationToken, "replace-line", "--fn", "clamp", "--line", "ensures result >= low", "--text", "ensures result >= low - 1").ConfigureAwait(false);
        run.Refused("AGNI3040");
        Check.Contains("a.agni:3:5: error AGNI3040: ", run.Error);
        Check.Contains("touches a promise, and a.baseline.json locks the promises of ", run.Error);
        Check.Contains("Only a person can approve a promise change, with agni contracts --approve.", run.Error);
        EditRun json = await EditAsync(path, cancellationToken, "replace-line", "--fn", "clamp", "--line", "ensures result >= low", "--text", "ensures result >= low - 1", "--json").ConfigureAwait(false);
        json.Refused("AGNI3040");
        JsonElement root = json.Json();
        Check.Equal("refused", root.GetProperty("status").GetString(), "status");
        Check.Equal("AGNI3040", root.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "code");
        Check.Contains("approval lock refused it", root.GetProperty("reason").GetString()!);
    }

    private static async Task A_new_or_removed_promise_in_a_locked_file_is_refused(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("lock-added"), Clamp, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        (await EditAsync(path, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires high < 1000").ConfigureAwait(false)).Refused("AGNI3041");
        (await EditAsync(path, cancellationToken, "remove-line", "--fn", "clamp", "--line", "1").ConfigureAwait(false)).Refused("AGNI3042");
        (await EditAsync(path, cancellationToken, "--instruction", """{"edit":"remove-line","fn":"clamp","line":"ensures result <= high"}""").ConfigureAwait(false)).Refused("AGNI304");
    }

    [Test]
    private static async Task Loop_lines_lemmas_and_bodies_of_a_locked_file_can_still_be_edited(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("lock-free-parts"), Largest, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await EditAsync(path, cancellationToken, "add-line", "--fn", "largest", "--loop", "1", "--text", "invariant i >= 1").ConfigureAwait(false)).Code, "invariant");
        Check.Equal(0, (await EditAsync(path, cancellationToken, "insert-lemma", "--text", Lemma).ConfigureAwait(false)).Code, "lemma");
        Check.Equal(0, (await EditAsync(path, cancellationToken, "add-line", "--fn", "add_zero", "--text", "ensures 0 + n == n").ConfigureAwait(false)).Code, "lemma line");
        Check.Equal(0, (await EditAsync(path, cancellationToken, "replace-body", "--fn", "main", "--text", "{\n    print(\"{largest([7])}\")\n}").ConfigureAwait(false)).Code, "body");
        (int code, _, string error) = await AgniAsync(cancellationToken, "check", path).ConfigureAwait(false);
        Check.Equal(0, code, "the edited file still passes agni check: " + error);
    }

    private static async Task A_locked_promise_cannot_be_edited_while_the_file_has_errors(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("lock-errors"), Clamp, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(path, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, Clamp.Replace("    return x\n", "    return y\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        (await EditAsync(path, cancellationToken, "replace-line", "--fn", "clamp", "--line", "2", "--text", "ensures result >= 0").ConfigureAwait(false)).Refused("AGNI3385");
        Check.Equal(0, (await EditAsync(path, cancellationToken, "replace-body", "--fn", "clamp", "--text", "{\n    return low\n}").ConfigureAwait(false)).Code, "fixing the body is allowed");
    }

    [Test(Smoke = true)]
    private static Task Invalid_edit_requests_are_refused(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("invalid targets", Invalid_targets_are_refused),
                ("text does not fit", Text_that_does_not_fit_is_refused),
                ("malformed instruction", A_malformed_instruction_is_a_usage_error_and_changes_nothing),
            ], cancellationToken);

    private static async Task Invalid_targets_are_refused(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("missing name", A_name_that_does_not_exist_is_refused_with_what_is_there),
            ("ambiguous target", An_ambiguous_target_is_refused),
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

    private static async Task A_name_that_does_not_exist_is_refused_with_what_is_there(CancellationToken cancellationToken)
    {
        EditRun function = await EditTextAsync("missing-fn", Largest, cancellationToken, "add-line", "--fn", "biggest", "--text", "requires true").ConfigureAwait(false);
        function.Refused("AGNI3380");
        Check.Contains("There is no function or lemma named 'biggest' in ", function.Error);
        Check.Contains("Its functions and lemmas are: largest, main.", function.Error);
        EditRun loop = await EditTextAsync("missing-loop", Largest, cancellationToken, "add-line", "--fn", "largest", "--loop", "2", "--text", "invariant i > 0").ConfigureAwait(false);
        loop.Refused("AGNI3380");
        Check.Contains("Function largest has 1 loop, so there is no loop 2.", loop.Error);
        EditRun line = await EditTextAsync("missing-line", Clamp, cancellationToken, "remove-line", "--fn", "clamp", "--line", "ensures result == x").ConfigureAwait(false);
        line.Refused("AGNI3380");
        Check.Contains("The lines of function clamp are: 1 'requires low <= high'; 2 'ensures result >= low'; 3 'ensures result <= high'.", line.Error);
        (await EditTextAsync("missing-number", Clamp, cancellationToken, "remove-line", "--fn", "clamp", "--line", "4").ConfigureAwait(false)).Refused("AGNI3380");
        (await EditTextAsync("missing-local", Largest, cancellationToken, "rename-local", "--fn", "largest", "--name", "worst", "--to", "w").ConfigureAwait(false)).Refused("AGNI3380");
        (await EditTextAsync("parameter", Largest, cancellationToken, "rename-local", "--fn", "largest", "--name", "values", "--to", "items").ConfigureAwait(false)).Refused("AGNI3380");
        (await EditTextAsync("missing-after", Largest, cancellationToken, "insert-lemma", "--after", "nowhere", "--text", Lemma).ConfigureAwait(false)).Refused("AGNI3380");
    }

    private static async Task An_ambiguous_target_is_refused(CancellationToken cancellationToken)
    {
        string twice = Clamp.Replace("    ensures result <= high\n", "    ensures result <= high\n    ensures result <= high\n", StringComparison.Ordinal);
        EditRun line = await EditTextAsync("ambiguous-line", twice, cancellationToken, "remove-line", "--fn", "clamp", "--line", "ensures result <= high").ConfigureAwait(false);
        line.Refused("AGNI3381");
        Check.Contains("choose it by its number instead", line.Error);
        const string Shadow = "fn f(n: Int) -> Int {\n    let x = n\n    if n > 0 {\n        let x = 2\n        return x\n    }\n    return x\n}\n";
        EditRun local = await EditTextAsync("ambiguous-local", Shadow, cancellationToken, "rename-local", "--fn", "f", "--name", "x", "--to", "y").ConfigureAwait(false);
        local.Refused("AGNI3381");
        Check.Contains("'x' is declared 2 times in function f (lines 2, 4)", local.Error);
    }

    private static async Task Text_that_does_not_fit_is_refused(CancellationToken cancellationToken)
    {
        (await EditTextAsync("wrong-word", Largest, cancellationToken, "add-line", "--fn", "largest", "--loop", "1", "--text", "ensures result > 0").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("two-lines", Clamp, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires x > 0\n}\nfn evil() {").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("broken-line", Clamp, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires x > (").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("not-a-block", Clamp, cancellationToken, "replace-body", "--fn", "clamp", "--text", "return x").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("unbalanced", Clamp, cancellationToken, "replace-body", "--fn", "clamp", "--text", "{\n    return x\n}\n}\nfn sneak() {\n}").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("two-items", Clamp, cancellationToken, "insert-function", "--text", "fn a() {}\nfn b() {}").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("lemma-as-fn", Clamp, cancellationToken, "insert-function", "--text", Lemma).ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("name-taken", Clamp, cancellationToken, "insert-function", "--text", "fn clamp() {}").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("bad-name", Largest, cancellationToken, "rename-local", "--fn", "largest", "--name", "best", "--to", "while").ConfigureAwait(false)).Refused("AGNI3382");
        (await EditTextAsync("used-name", Largest, cancellationToken, "rename-local", "--fn", "largest", "--name", "best", "--to", "values").ConfigureAwait(false)).Refused("AGNI3382");
    }

    [Test(Smoke = true)]
    private static async Task Edits_are_refused_when_the_source_has_errors(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("new check errors", An_edit_that_adds_check_errors_is_refused_and_lists_them),
            ("existing syntax errors", A_file_with_syntax_errors_is_not_edited),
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

    private static async Task An_edit_that_adds_check_errors_is_refused_and_lists_them(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("new-errors", Clamp, cancellationToken, "replace-body", "--fn", "clamp", "--text", "{\n    return missing\n}").ConfigureAwait(false);
        run.Refused("AGNI3383");
        Check.Contains("would add errors that agni check would report, so it was not made: AGNI2001 at line 6 of the edited file: ", run.Error);
        (await EditTextAsync("order", Clamp, cancellationToken, "add-line", "--fn", "clamp", "--loop", "1", "--text", "invariant x > 0").ConfigureAwait(false)).Refused("AGNI3380");
        (await EditTextAsync("decreases-on-for", "fn s(n: Int) -> Int {\n    var t = 0\n    for i in 0..n {\n        t += 1\n    }\n    return t\n}\n", cancellationToken,
            "add-line", "--fn", "s", "--loop", "1", "--text", "decreases n - i").ConfigureAwait(false)).Refused("AGNI3383");
    }

    private static async Task A_file_with_syntax_errors_is_not_edited(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("syntax", "fn f() -> Int {\n    return (1\n}\n", cancellationToken, "add-line", "--fn", "f", "--text", "ensures result == 1").ConfigureAwait(false);
        run.Refused("AGNI3384");
        Check.Contains("cannot be edited until it parses cleanly", run.Error);
    }

    private static async Task A_malformed_instruction_is_a_usage_error_and_changes_nothing(CancellationToken cancellationToken)
    {
        (string Word, string[] Args)[] cases =
        [
            ("is not an edit instruction", ["add-promise", "--fn", "clamp", "--text", "requires x > 0"]),
            ("add-line needs --text.", ["add-line", "--fn", "clamp"]),
            ("add-line does not use --after.", ["add-line", "--fn", "clamp", "--text", "requires x > 0", "--after", "clamp"]),
            ("--loop needs a whole number from 1", ["add-line", "--fn", "clamp", "--loop", "0", "--text", "invariant x > 0"]),
            ("needs an instruction after the file", []),
            ("--instruction needs one JSON object", ["--instruction", "[1]"]),
            ("\"colour\" is not a field of an edit instruction", ["--instruction", """{"edit":"remove-line","fn":"clamp","line":1,"colour":"red"}"""]),
            ("takes only the .agni file, but 'add-line' came after it", ["add-line", "--instruction", """{"fn":"clamp"}"""]),
            ("takes only the .agni file, but 'add-line' came after it", ["add-line", "--instruction", "text"]),
            ("cannot be given as well", ["--instruction", """{"edit":"remove-line","fn":"clamp","line":1}""", "--fn", "clamp"]),
        ];
        foreach ((string word, string[] args) in cases)
        {
            EditRun run = await EditTextAsync("usage", Clamp, cancellationToken, args).ConfigureAwait(false);
            Check.Equal(ExitCodes.Usage, run.Code, word + ": " + run.Error);
            Check.Contains(word, run.Error);
            Check.Equal(1, run.Error.TrimEnd().Split('\n').Length, "one message: " + run.Error);
            run.Unchanged();
        }

        const string Marked = "\uFEFF" + Clamp;
        string path = await WriteAsync(Folder("byte-order-mark"), Marked, cancellationToken).ConfigureAwait(false);
        EditRun marked = await EditAsync(path, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires x > 0").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, marked.Code, marked.Error);
        Check.True((await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)).AsSpan().StartsWith("fn"u8), "the byte order mark is removed");
    }

    [Test]
    private static async Task Help_for_edit_lists_every_instruction(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await AgniAsync(cancellationToken, "edit", "--help").ConfigureAwait(false);
        Check.Equal(0, code, "exit code");
        foreach (string name in new[] { "add-line", "replace-line", "remove-line", "replace-body", "insert-function", "insert-lemma", "rename-local" })
        {
            Check.Contains("  " + name + " ", output);
        }

        Check.Contains("--dry-run", output);
        Check.Contains("--instruction <json>", output);
    }
}
