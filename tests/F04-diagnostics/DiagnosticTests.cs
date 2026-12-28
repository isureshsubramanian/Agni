using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Diagnostics;

internal static class DiagnosticTests
{
    [Test]
    private static Task Diagnostic_catalog_and_code_registry(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("design and feature numbers in messages", Catalog_and_verify_reasons_use_no_design_or_feature_numbers),
                ("diagnostic code registry", Diagnostic_code_registry),
            ],
            cancellationToken);

    private static async Task Catalog_and_verify_reasons_use_no_design_or_feature_numbers(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var numbers = new Regex(@"\b(?:D-\d+|F\d+)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        foreach (DiagnosticCodeInfo entry in DiagnosticCodes.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.True(!numbers.IsMatch(entry.Title) && !numbers.IsMatch(entry.Explanation), entry.Code);
        }

        foreach (FieldInfo field in typeof(Limits).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (field.GetValue(null) is string reason)
            {
                Check.True(!numbers.IsMatch(reason), field.Name + ": " + reason);
            }
        }
    }

    private const string TestCode = "AGNI9001";

    private static readonly SourceFile Main = new("main.agni", "let x = foo(1)\nlet y = 2\n");

    private static SourceLocation At(SourceFile file, int start, int length) => new(file, new TextSpan(start, length));

    private static Diagnostic UnknownFoo(bool machineSafe = true) => new(
        TestCode,
        Severity.Error,
        "foo is not known",
        At(Main, 8, 3),
        [new RelatedLocation(At(Main, 19, 1), "a similar name is here")],
        [new SuggestedFix("Use food", [new TextEdit(At(Main, 8, 3), "food")], machineSafe)]);

    private static Diagnostic WithEdits(SourceFile file, bool machineSafe, params (int Start, int Length, string Replacement)[] edits) => new(
        TestCode,
        Severity.Warning,
        "test",
        At(file, 0, 0),
        fixes: [new SuggestedFix("fix", [.. edits.Select(e => new TextEdit(At(file, e.Start, e.Length), e.Replacement))], machineSafe)]);

    [Test(Smoke = true)]
    private static Task Diagnostic_text_and_json_rendering(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("diagnostic text rendering", Diagnostic_text_rendering),
                ("diagnostic json rendering", Diagnostic_json_rendering),
            ],
            cancellationToken);

    private static Task Diagnostic_text_rendering(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Header, source and fixes", Text_output_has_header_source_line_caret_and_fix),
                ("Caret positions", Carets_follow_the_first_line_and_count_runes),
                ("Fix wording", Fix_words_say_insert_delete_and_unsafe),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Text_output_has_header_source_line_caret_and_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string expected =
            "main.agni:1:9: error AGNI9001: foo is not known\n"
            + "  1 | let x = foo(1)\n"
            + "    |         ^^^\n"
            + "  see main.agni:2:5: a similar name is here\n"
            + "  2 | let y = 2\n"
            + "    |     ^\n"
            + "  fix (machine-safe): Use food\n"
            + "    replace \"foo\" from line 1, column 9 to line 1, column 12 with \"food\"\n";
        Check.Equal(expected, DiagnosticText.Format(UnknownFoo()));
    }

    private static async Task Carets_follow_the_first_line_and_count_runes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var tabbed = new SourceFile("t.agni", "\t🔥 é bad");
        (string Label, Diagnostic Diagnostic, string[] ExpectedParts)[] cases =
        [
            ("tab and emoji", new Diagnostic(TestCode, Severity.Note, "n", At(tabbed, 6, 3)),
                ["t.agni:1:6: note AGNI9001: n\n", "    | \t    ^^^\n"]),
            ("point span", new Diagnostic(TestCode, Severity.Warning, "w", At(Main, 14, 0)),
                ["    | " + new string(' ', 14) + "^\n"]),
            ("multiline span", new Diagnostic(TestCode, Severity.Warning, "w", At(Main, 12, 8)),
                ["    | " + new string(' ', 12) + "^^\n"]),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = DiagnosticText.Format(row.Diagnostic);
            foreach (string part in row.ExpectedParts)
            {
                Check.True(text.Contains(part, StringComparison.Ordinal), $"{row.Label}: expected to find <{part}> in:\n{text}");
            }
        }
    }

    private static async Task Fix_words_say_insert_delete_and_unsafe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = DiagnosticText.Format(WithEdits(Main, false, (0, 0, "pub "), (11, 3, string.Empty)));
        Check.Contains("  fix (check before applying): fix\n", text);
        Check.Contains("    insert \"pub \" at line 1, column 1\n", text);
        Check.Contains("    delete \"(1)\" from line 1, column 12 to line 1, column 15\n", text);
        Diagnostic shared = WithEdits(Main, true, (0, 0, "pub "));
        string twice = DiagnosticText.Format([shared, shared]);
        Check.Equal(2, twice.Split("insert \"pub \"").Length, "one shared fix lists its edits once");
        Check.Contains("  fix (machine-safe): fix (the same edits as above)\n", twice);
        string newline = DiagnosticText.Format(WithEdits(Main, true, (14, 1, "\t\"")));
        Check.Contains("replace \"\\n\" from line 1, column 15 to line 2, column 1 with \"\\t\\\"\"", newline);
    }

    private static Task Diagnostic_json_rendering(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Documented shape", Json_has_the_documented_shape),
                ("Field order", Json_field_order_is_stable),
                ("Empty lists and unusual text", Json_keeps_empty_lists_and_odd_text),
                ("No diagnostics", Json_of_no_diagnostics_is_an_empty_list),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Json_has_the_documented_shape(CancellationToken cancellationToken)
    {
        await Task.Yield();
        using JsonDocument document = JsonDocument.Parse(DiagnosticJson.ToJson([UnknownFoo()]));
        JsonElement root = document.RootElement;
        Check.Equal(1, root.GetProperty("formatVersion").GetInt32(), "formatVersion");
        Check.Equal(1, root.GetProperty("diagnostics").GetArrayLength(), "count");
        JsonElement d = root.GetProperty("diagnostics")[0];
        Check.Equal(TestCode, d.GetProperty("code").GetString(), "code");
        Check.Equal("error", d.GetProperty("severity").GetString(), "severity");
        Check.Equal("foo is not known", d.GetProperty("message").GetString(), "message");
        Check.Equal("main.agni", d.GetProperty("file").GetString(), "file");
        Check.Equal(1, d.GetProperty("start").GetProperty("line").GetInt32(), "start line");
        Check.Equal(9, d.GetProperty("start").GetProperty("column").GetInt32(), "start column");
        Check.Equal(1, d.GetProperty("end").GetProperty("line").GetInt32(), "end line");
        Check.Equal(12, d.GetProperty("end").GetProperty("column").GetInt32(), "end column");
        Check.Equal(8, d.GetProperty("offset").GetInt32(), "offset");
        Check.Equal(3, d.GetProperty("length").GetInt32(), "length");

        JsonElement related = d.GetProperty("related")[0];
        Check.Equal("a similar name is here", related.GetProperty("label").GetString(), "label");
        Check.Equal(2, related.GetProperty("start").GetProperty("line").GetInt32(), "related line");
        Check.Equal(5, related.GetProperty("start").GetProperty("column").GetInt32(), "related column");

        JsonElement fix = d.GetProperty("fixes")[0];
        Check.Equal("Use food", fix.GetProperty("title").GetString(), "title");
        Check.True(fix.GetProperty("machineSafe").GetBoolean(), "machineSafe");
        JsonElement edit = fix.GetProperty("edits")[0];
        Check.Equal("food", edit.GetProperty("replacement").GetString(), "replacement");
        Check.Equal(8, edit.GetProperty("offset").GetInt32(), "edit offset");
        Check.Equal(3, edit.GetProperty("length").GetInt32(), "edit length");
        Check.Equal("main.agni", edit.GetProperty("file").GetString(), "edit file");
    }

    private static async Task Json_field_order_is_stable(CancellationToken cancellationToken)
    {
        await Task.Yield();
        using JsonDocument document = JsonDocument.Parse(DiagnosticJson.ToJson([UnknownFoo()], indented: false));
        JsonElement d = document.RootElement.GetProperty("diagnostics")[0];
        Check.SameItems(
            ["code", "severity", "message", "file", "start", "end", "offset", "length", "related", "fixes"],
            d.EnumerateObject().Select(p => p.Name));
        Check.SameItems(
            ["file", "start", "end", "offset", "length", "replacement"],
            d.GetProperty("fixes")[0].GetProperty("edits")[0].EnumerateObject().Select(p => p.Name));
    }

    private static async Task Json_keeps_empty_lists_and_odd_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("dir/ünï \"q\".agni", "🔥\r\nx");
        var diagnostic = new Diagnostic(TestCode, Severity.Note, "line\nbreak \"quoted\" é", At(file, 4, 1));
        using JsonDocument document = JsonDocument.Parse(DiagnosticJson.ToJson([diagnostic]));
        JsonElement d = document.RootElement.GetProperty("diagnostics")[0];
        Check.Equal("note", d.GetProperty("severity").GetString(), "severity");
        Check.Equal("line\nbreak \"quoted\" é", d.GetProperty("message").GetString(), "message");
        Check.Equal("dir/ünï \"q\".agni", d.GetProperty("file").GetString(), "file");
        Check.Equal(2, d.GetProperty("start").GetProperty("line").GetInt32(), "line after crlf");
        Check.Equal(0, d.GetProperty("related").GetArrayLength(), "related");
        Check.Equal(0, d.GetProperty("fixes").GetArrayLength(), "fixes");
    }

    private static async Task Json_of_no_diagnostics_is_an_empty_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        using JsonDocument document = JsonDocument.Parse(DiagnosticJson.ToJson([]));
        Check.Equal(0, document.RootElement.GetProperty("diagnostics").GetArrayLength(), "count");
    }

    [Test]
    private static async Task Malformed_diagnostics_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.True(Throws(() => new Diagnostic("E0001", Severity.Error, "m", At(Main, 0, 1))), "bad code");
        Check.True(Throws(() => new Diagnostic(TestCode, Severity.Error, " ", At(Main, 0, 1))), "empty message");
        Check.True(Throws(() => new Diagnostic(TestCode, (Severity)7, "m", At(Main, 0, 1))), "unknown severity");
        Check.True(Throws(() => At(Main, 20, 10)), "span past the end");
        Check.True(Throws(() => new SuggestedFix("t", [], true)), "fix with no edits");
    }

    [Test(Smoke = true)]
    private static Task Diagnostic_edit_application_and_conflicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("applying diagnostic edits", Applying_diagnostic_edits),
                ("rejecting conflicting diagnostic edits", Rejecting_conflicting_diagnostic_edits),
            ],
            cancellationToken);

    private static Task Applying_diagnostic_edits(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Machine safety", Only_machine_safe_fixes_are_applied),
                ("Edit ordering", Several_edits_apply_from_back_to_front_correctly),
                ("Touching and repeated edits", Touching_edits_and_repeated_edits_are_fine),
                ("Other files and stale text", Edits_for_other_files_or_old_text_are_handled),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Only_machine_safe_fixes_are_applied(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, bool MachineSafe, string Text, int AppliedFixes)[] cases =
        [
            ("machine-safe", true, "let x = food(1)\nlet y = 2\n", 1),
            ("needs a person", false, Main.Text, 0),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FixResult result = FixApplier.Apply(Main, [UnknownFoo(machineSafe: row.MachineSafe)]);
            Check.True(result.Succeeded, $"{row.Label}: {string.Join(" ", result.Problems)}");
            Check.Equal(row.Text, result.Text, $"{row.Label}: text");
            Check.Equal(row.AppliedFixes, result.AppliedFixes, $"{row.Label}: fixes");
        }
    }

    private static async Task Several_edits_apply_from_back_to_front_correctly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "abcdef");
        FixResult result = FixApplier.Apply(file, [
            WithEdits(file, true, (4, 2, "XYZ"), (0, 0, ">")),
            WithEdits(file, true, (1, 1, string.Empty), (2, 0, "+")),
        ]);
        Check.True(result.Succeeded, string.Join(" ", result.Problems));
        Check.Equal(">a+cdXYZ", result.Text, "text");
        Check.Equal(2, result.AppliedFixes, "fixes");
    }

    private static Task Rejecting_conflicting_diagnostic_edits(CancellationToken cancellationToken)
    {
        (string Label, string Text, (int Start, int Length, string Replacement) First,
            (int Start, int Length, string Replacement) Second, string? ExpectedProblem)[] rows =
        [
            ("overlapping edits", "abcdef", (1, 3, "X"), (3, 2, "Y"), "both change line 1, column 4"),
            ("competing insertions", "abc", (1, 0, "X"), (1, 0, "Y"), null),
            ("insertion inside a replacement", "abc", (0, 3, "Z"), (1, 0, "Y"), null),
        ];
        FunctionRows.Run(rows, static row => row.Label, static row =>
        {
            var file = new SourceFile("a.agni", row.Text);
            FixResult result = FixApplier.Apply(file, [WithEdits(file, true, row.First), WithEdits(file, true, row.Second)]);
            Check.True(!result.Succeeded, "conflicting edits must be refused");
            if (row.ExpectedProblem is string expectedProblem)
            {
                Check.Equal(file.Text, result.Text, "nothing changes");
                Check.Equal(0, result.AppliedFixes, "fixes");
                Check.Contains(expectedProblem, result.Problems[0]);
            }
        }, cancellationToken);
        return Task.CompletedTask;
    }

    private static async Task Touching_edits_and_repeated_edits_are_fine(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "abc");
        FixResult result = FixApplier.Apply(file, [
            WithEdits(file, true, (0, 1, "A"), (1, 0, "_"), (1, 1, "B")),
            WithEdits(file, true, (0, 1, "A")),
        ]);
        Check.True(result.Succeeded, string.Join(" ", result.Problems));
        Check.Equal("A_Bc", result.Text, "text");
    }

    private static async Task Edits_for_other_files_or_old_text_are_handled(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "abc");
        var other = new SourceFile("b.agni", "xyz");
        FixResult result = FixApplier.Apply(file, [WithEdits(other, true, (0, 1, "Q")), WithEdits(file, true, (2, 1, "C"))]);
        Check.Equal("abC", result.Text, "only this file's edits");
        Check.Equal(1, result.AppliedFixes, "fixes for this file");

        var older = new SourceFile("a.agni", "abcd");
        FixResult stale = FixApplier.Apply(file, [WithEdits(older, true, (3, 1, "D"))]);
        Check.True(!stale.Succeeded, "edit made for an older text");
        Check.Contains("different version", stale.Problems[0]);
    }

    private static Task Diagnostic_code_registry(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Registered codes", Registry_codes_are_unique_and_well_formed),
                ("Problems detected", Registry_check_finds_every_kind_of_problem),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Registry_codes_are_unique_and_well_formed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<string> problems = DiagnosticCodes.Check(DiagnosticCodes.All);
        Check.Equal(0, problems.Count, string.Join(" ", problems));
        Check.True(DiagnosticCodes.Find("AGNI0001") is { Title: "No packages allowed" }, "AGNI0001 is registered");
        Check.True(DiagnosticCodes.Find("AGNI9001") is null, "test code is not registered");
    }

    private static async Task Registry_check_finds_every_kind_of_problem(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<string> problems = DiagnosticCodes.Check([
            new DiagnosticCodeInfo("AGNI0002", "t", "e"),
            new DiagnosticCodeInfo("AGNI0002", "t", "e"),
            new DiagnosticCodeInfo("AGNI0001", "t", "e"),
            new DiagnosticCodeInfo("AGNI12", "t", "e"),
            new DiagnosticCodeInfo("AGNI0003", " ", string.Empty),
        ]);
        Check.Equal(6, problems.Count, string.Join(" | ", problems));
        Check.Contains("more than once", problems[0]);

        foreach (string bad in (string[])["", "AGNI", "agni0001", "AGNI00001", "AGNI000a", "AGNI０００１", "XGNI0001"])
        {
            Check.True(!DiagnosticCodes.IsWellFormed(bad), $"'{bad}' is not a code");
        }

        Check.True(DiagnosticCodes.IsWellFormed("AGNI0000"), "AGNI0000 is well formed");
    }

    [Test]
    private static async Task Agni0001_matches_the_build_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string? root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory);
        Check.True(root is not null, "the repository root was found");
        string targets = await File.ReadAllTextAsync(Path.Combine(root!, "Directory.Build.targets"), cancellationToken);
        Check.Contains("Code=\"" + DiagnosticCodes.NoPackagesAllowed.Code + "\"", targets);
    }

    private static bool Throws(Func<object> create)
    {
        try
        {
            _ = create();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
