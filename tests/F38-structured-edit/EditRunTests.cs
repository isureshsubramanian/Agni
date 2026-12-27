using System.Text.Json;
using Agni.TestRunner;
using static Agni.Tests.Editing.EditKit;

namespace Agni.Tests.Editing;

internal static class EditRunTests
{
    [Test(Smoke = true)]
    private static Task Line_edits_preserve_promise_and_loop_layout(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("add a loop line", Add_line_puts_a_stays_true_line_on_the_loop_of_largest),
                ("requires and ensures", Add_line_puts_requires_after_the_requires_lines_and_ensures_after_the_ensures_lines),
                ("function without promises", Add_line_to_a_function_without_lines_moves_the_brace_to_its_own_line),
                ("decreases", Decreases_goes_after_the_other_lines_of_a_loop_and_of_a_function),
                ("replace by text or number", Replace_line_finds_a_promise_by_its_text_or_its_number),
                ("an edit follows a linked folder before applying a parent step", static async rowToken =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        return;
                    }

                    using var kit = Agni.Tests.Tooling.CliKit.Open("f38-linked-parent");
                    const string source = "fn main() {}\n";
                    Directory.CreateDirectory(Path.Combine(kit.Folder, "other", "deep"));
                    string decoy = await kit.WriteAsync("a.agni", source, rowToken).ConfigureAwait(false);
                    string target = await kit.WriteAsync(Path.Combine("other", "a.agni"), source, rowToken).ConfigureAwait(false);
                    Directory.CreateSymbolicLink(Path.Combine(kit.Folder, "ld"), Path.Combine("other", "deep"));
                    File.CreateSymbolicLink(Path.Combine(kit.Folder, "link.agni"), Path.Combine("ld", "..", "a.agni"));
                    ProcessResult result = await kit.AgniAsync(rowToken, "edit", "link.agni",
                        "insert-function", "--after", "main", "--text", "fn added() {}").ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, result.Error);
                    Check.Equal(source, await File.ReadAllTextAsync(decoy, rowToken).ConfigureAwait(false), "decoy unchanged");
                    Check.Contains("fn added() {}", await File.ReadAllTextAsync(target, rowToken).ConfigureAwait(false));
                }),
                ("simultaneous edits keep each successful change", Simultaneous_edits_keep_each_change),
            ], cancellationToken);

    private static async Task Simultaneous_edits_keep_each_change(CancellationToken cancellationToken)
    {
        using var kit = Agni.Tests.Tooling.CliKit.Open("f38-simultaneous");
        string path = await kit.WriteAsync("a.agni", "fn main() {}\n", cancellationToken).ConfigureAwait(false);
        string[] names = ["first", "second", "third", "fourth"];
        ProcessResult[] results = await Task.WhenAll(names.Select(name => kit.AgniAsync(cancellationToken,
            "edit", "a.agni", "insert-function", "--after", "main", "--text", $"fn {name}() {{}}"))).ConfigureAwait(false);
        string final = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < names.Length; i++)
        {
            Check.Equal(0, results[i].ExitCode, results[i].Error);
            Check.Contains($"fn {names[i]}() {{}}", final);
        }

        Check.SameItems(["a.agni"], kit.FileNames(), "edit leaves only the source file");
    }

    private static async Task Add_line_puts_a_stays_true_line_on_the_loop_of_largest(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("add-invariant", Largest, cancellationToken,
            "add-line", "--fn", "largest", "--loop", "1", "--text", "invariant forall v in values[0..i]: v <= best").ConfigureAwait(false);
        string expected = Largest.Replace(
            "        invariant 1 <= i and i <= values.length\n",
            "        invariant 1 <= i and i <= values.length\n        invariant forall v in values[0..i]: v <= best\n",
            StringComparison.Ordinal);
        Edited(run, expected);
        Check.Contains("added 'invariant forall v in values[0..i]: v <= best' to loop 1 of function largest", run.Output);
    }

    private static async Task Add_line_puts_requires_after_the_requires_lines_and_ensures_after_the_ensures_lines(CancellationToken cancellationToken)
    {
        string folder = Folder("add-order");
        string path = await WriteAsync(folder, Clamp, cancellationToken).ConfigureAwait(false);
        Edited(await EditAsync(path, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires high < 1000").ConfigureAwait(false),
            Clamp.Replace("    requires low <= high\n", "    requires low <= high\n    requires high < 1000\n", StringComparison.Ordinal));
        string withRequires = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Edited(await EditAsync(path, cancellationToken, "add-line", "--fn", "clamp", "--text", "ensures result >= low   and   result <= high").ConfigureAwait(false),
            withRequires.Replace("    ensures result <= high\n", "    ensures result <= high\n    ensures result >= low and result <= high\n", StringComparison.Ordinal));
    }

    private static async Task Add_line_to_a_function_without_lines_moves_the_brace_to_its_own_line(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("add-first", "fn twice(n: Int) -> Int {\n    return n * 2\n}\n", cancellationToken,
            "add-line", "--fn", "twice", "--text", "requires n >= 0 and n <= 1000").ConfigureAwait(false);
        Edited(run, "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n{\n    return n * 2\n}\n");
    }

    private static async Task Decreases_goes_after_the_other_lines_of_a_loop_and_of_a_function(CancellationToken cancellationToken)
    {
        const string Before = "fn count(n: Int) -> Int\n    requires n >= 0\n{\n    if n == 0 {\n        return 0\n    }\n    return count(n - 1)\n}\n";
        EditRun run = await EditTextAsync("add-decreases", Before, cancellationToken, "add-line", "--fn", "count", "--text", "decreases n").ConfigureAwait(false);
        Edited(run, Before.Replace("    requires n >= 0\n", "    requires n >= 0\n    decreases n\n", StringComparison.Ordinal));
        const string Loop = "fn up(n: Int) -> Int\n    requires n >= 0\n{\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return i\n}\n";
        string path = await WriteAsync(Folder("add-loop-lines"), Loop, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await EditAsync(path, cancellationToken, "add-line", "--fn", "up", "--loop", "1", "--text", "decreases n - i").ConfigureAwait(false)).Code, "decreases");
        Edited(await EditAsync(path, cancellationToken, "add-line", "--fn", "up", "--loop", "1", "--text", "invariant 0 <= i and i <= n").ConfigureAwait(false),
            "fn up(n: Int) -> Int\n    requires n >= 0\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n");
    }

    private static async Task Replace_line_finds_a_promise_by_its_text_or_its_number(CancellationToken cancellationToken)
    {
        string path = await WriteAsync(Folder("replace-line"), Clamp, cancellationToken).ConfigureAwait(false);
        EditRun byText = await EditAsync(path, cancellationToken, "replace-line", "--fn", "clamp", "--line", "ensures result>=low", "--text", "ensures result >= low and result >= 0 - 1000000").ConfigureAwait(false);
        string first = Clamp.Replace("    ensures result >= low\n", "    ensures result >= low and result >= 0 - 1000000\n", StringComparison.Ordinal);
        Edited(byText, first);
        Check.Contains("replaced 'ensures result >= low' with 'ensures result >= low and result >= 0 - 1000000' in function clamp", byText.Output);
        EditRun byNumber = await EditAsync(path, cancellationToken, "replace-line", "--fn", "clamp", "--line", "3", "--text", "ensures result <= high + 0").ConfigureAwait(false);
        Edited(byNumber, first.Replace("    ensures result <= high\n", "    ensures result <= high + 0\n", StringComparison.Ordinal));
    }

    [Test]
    private static async Task Remove_line_takes_out_one_loop_line_and_its_end_of_line_note(CancellationToken cancellationToken)
    {
        string note = " " + new string('/', 2) + " why it ends";
        string before = Largest.Replace("        decreases values.length - i\n", "        decreases values.length - i" + note + "\n", StringComparison.Ordinal);
        EditRun run = await EditTextAsync("remove-line", before, cancellationToken, "remove-line", "--fn", "largest", "--loop", "1", "--line", "2").ConfigureAwait(false);
        Edited(run, Largest.Replace("        decreases values.length - i\n", string.Empty, StringComparison.Ordinal));
        Check.Contains("removed 'decreases values.length - i' from loop 1 of function largest", run.Output);
    }

    [Test]
    private static async Task Replace_body_swaps_the_block_and_lays_it_out(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("replace-body", Largest, cancellationToken,
            "replace-body", "--fn", "main", "--text", "{\nlet top = largest([1, 2])\n  print(\"{top}\")\n}").ConfigureAwait(false);
        Edited(run, Largest.Replace("    print(\"{largest([3, 9, 4])}\")\n", "    let top = largest([1, 2])\n    print(\"{top}\")\n", StringComparison.Ordinal));
    }

    [Test(Smoke = true)]
    private static async Task Insert_lemma_puts_a_helper_fact_after_the_named_item(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("insert-lemma", Largest, cancellationToken,
            "insert-lemma", "--after", "largest", "--text", "lemma add_zero(n: Int)\n  ensures n + 0 == n\n{\n}").ConfigureAwait(false);
        Edited(run, Largest.Replace("}\n\nfn main", "}\n\nlemma add_zero(n: Int)\n    ensures n + 0 == n\n{}\n\nfn main", StringComparison.Ordinal));
        Check.Contains("inserted lemma add_zero after function largest", run.Output);
    }

    [Test]
    private static async Task Insert_function_without_after_goes_at_the_end_of_the_file(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("insert-function", Clamp, cancellationToken,
            "insert-function", "--text", "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n{\n    return n * 2\n}").ConfigureAwait(false);
        Edited(run, Clamp + "\nfn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n{\n    return n * 2\n}\n");
        Check.Contains("inserted function twice at the end of the file", run.Output);
    }

    [Test(Smoke = true)]
    private static async Task Rename_local_changes_the_declaration_every_use_and_text_holes_but_not_fields_or_argument_names(CancellationToken cancellationToken)
    {
        const string Before = """
            record Box {
                best: Int
            }

            fn show(best: Int) {
                print("{best}")
            }

            fn pick(values: List<Int>) -> Int {
                var best = values[0]
                for i in 0..values.length {
                    if values[i] > best {
                        best = values[i]
                    }
                }
                let box = Box(best: best)
                print("{best} {box.best}")
                show(best: best)
                return box.best
            }

            """;
        EditRun run = await EditTextAsync("rename-local", Before, cancellationToken, "rename-local", "--fn", "pick", "--name", "best", "--to", "top").ConfigureAwait(false);
        string expected = Before
            .Replace("    var best = values[0]", "    var top = values[0]", StringComparison.Ordinal)
            .Replace("values[i] > best {", "values[i] > top {", StringComparison.Ordinal)
            .Replace("            best = values[i]", "            top = values[i]", StringComparison.Ordinal)
            .Replace("Box(best: best)", "Box(best: top)", StringComparison.Ordinal)
            .Replace("print(\"{best} {box.best}\")", "print(\"{top} {box.best}\")", StringComparison.Ordinal)
            .Replace("show(best: best)", "show(best: top)", StringComparison.Ordinal);
        Edited(run, expected);
        Check.Contains("renamed 'best' to 'top' in function pick (6 places)", run.Output);
        const string Dotted = "fn size(xs: List<Int>) -> Int {\n    let n = xs.length\n    return n\n}\n";
        EditRun dotted = await EditTextAsync("rename-dotted", Dotted, cancellationToken, "rename-local", "--fn", "size", "--name", "n", "--to", "length").ConfigureAwait(false);
        Edited(dotted, "fn size(xs: List<Int>) -> Int {\n    let length = xs.length\n    return length\n}\n");
    }

    [Test]
    private static async Task The_json_form_gives_the_same_file_as_the_option_form(CancellationToken cancellationToken)
    {
        EditRun options = await EditTextAsync("json-a", Clamp, cancellationToken, "remove-line", "--fn", "clamp", "--line", "ensures result <= high").ConfigureAwait(false);
        string instruction = """{"edit":"remove-line","fn":"clamp","line":"ensures result <= high"}""";
        EditRun json = await EditTextAsync("json-b", Clamp, cancellationToken, "--instruction", instruction, "--json").ConfigureAwait(false);
        Check.Equal(0, json.Code, "exit code: " + json.Output);
        Check.Equal(options.After, json.After, "same result");
        JsonElement root = json.Json();
        Check.Equal("edited", root.GetProperty("status").GetString(), "status");
        Check.Equal("remove-line", root.GetProperty("edit").GetString(), "edit");
        Check.True(root.GetProperty("changed").GetBoolean(), "changed");
        Check.Contains("-    ensures result <= high\n", root.GetProperty("diff").GetString()!);
        EditRun numbered = await EditTextAsync("json-c", Clamp, cancellationToken, "--instruction", """{"edit":"remove-line","fn":"clamp","line":3}""").ConfigureAwait(false);
        Check.Equal(options.After, numbered.After, "a line number in JSON");
    }

    [Test(Smoke = true)]
    private static Task Preview_and_unchanged_edits_do_not_write(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("dry run", Dry_run_shows_the_diff_and_writes_nothing),
                ("unchanged edit", An_edit_that_gives_the_same_file_writes_nothing_and_says_unchanged),
            ], cancellationToken);

    private static async Task Dry_run_shows_the_diff_and_writes_nothing(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("dry-run", Clamp, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires x >= 0", "--dry-run").ConfigureAwait(false);
        Check.Equal(0, run.Code, "exit code: " + run.Error);
        run.Unchanged();
        Check.Contains("--- ", run.Output);
        Check.Contains("@@ -1,5 +1,6 @@\n fn clamp(x: Int, low: Int, high: Int) -> Int\n     requires low <= high\n+    requires x >= 0\n     ensures result >= low\n", run.Output);
        Check.Contains("Dry run: ", run.Output);
        EditRun json = await EditTextAsync("dry-run-json", Clamp, cancellationToken, "add-line", "--fn", "clamp", "--text", "requires x >= 0", "--dry-run", "--json").ConfigureAwait(false);
        json.Unchanged();
        JsonElement root = json.Json();
        Check.Equal("dry-run", root.GetProperty("status").GetString(), "status");
        Check.True(!root.GetProperty("changed").GetBoolean(), "nothing written");
        Check.Contains("+    requires x >= 0\n", root.GetProperty("diff").GetString()!);
    }

    [Test]
    private static async Task A_file_with_windows_line_endings_keeps_them(CancellationToken cancellationToken)
    {
        string before = Clamp.ReplaceLineEndings("\r\n");
        EditRun run = await EditTextAsync("crlf", before, cancellationToken, "insert-function", "--text", "fn one() -> Int {\n    return 1\n}").ConfigureAwait(false);
        Edited(run, before + "\r\nfn one() -> Int {\r\n    return 1\r\n}\r\n");
    }

    private static async Task An_edit_that_gives_the_same_file_writes_nothing_and_says_unchanged(CancellationToken cancellationToken)
    {
        EditRun run = await EditTextAsync("same", Clamp, cancellationToken, "replace-line", "--fn", "clamp", "--line", "1", "--text", "requires low <= high", "--json").ConfigureAwait(false);
        Check.Equal(0, run.Code, "exit code");
        run.Unchanged();
        Check.Equal("unchanged", run.Json().GetProperty("status").GetString(), "status");
    }
}
