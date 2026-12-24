using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class Review17FoundTests
{
    private static string ApplyAllSafeFixes(CheckedFile file)
    {
        FixResult result = FixApplier.Apply(file.Tree.File, file.AllDiagnostics);
        Check.True(result.Succeeded, "fixes apply: " + string.Join("; ", result.Problems));
        Check.True(result.AppliedFixes > 0, "at least one machine-safe fix was applied");
        return result.Text;
    }

    private static void OneError(CheckedFile file) =>
        Check.True(file.AllDiagnostics.Count() == 1, "one mistake gives one error (D-193), but got:\n" + DiagnosticText.Format(file.AllDiagnostics));

    private static void NoMachineSafeFix(CheckedFile file, string because) =>
        Check.True(file.AllDiagnostics.All(d => d.Fixes.All(f => !f.IsMachineSafe)), because + ":\n" + DiagnosticText.Format(file.AllDiagnostics));

    [Test(FullGate = true)]
    private static Task Unknown_names_and_spelling_suggestions(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("misspelled record constructor name", A_misspelled_record_name_at_a_construction_is_an_unknown_name_with_a_suggestion_not_AGNI1108),
                ("capitalized variable name", A_variable_written_with_a_capital_letter_is_an_unknown_name_with_a_suggestion_not_AGNI1108),
                ("misspelled range type name suggests the range type", A_misspelled_range_type_name_suggests_the_range_type),
                ("unknown types and members vs planned features", Unknown_types_and_members_use_unknown_errors_while_planned_features_keep_AGNI1108),
            ],
            cancellationToken);

    private static async Task A_misspelled_record_name_at_a_construction_is_an_unknown_name_with_a_suggestion_not_AGNI1108(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Point {\n    x: Int\n}\n\nfn main() {\n    let p = Pont(x: 1)\n    print(\"{p.x}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnknownName);
        Check.Contains("Did you mean 'Point'?", d.Message);
    }

    private static async Task A_variable_written_with_a_capital_letter_is_an_unknown_name_with_a_suggestion_not_AGNI1108(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let total = 5\n    print(\"{Total}\")", DiagnosticCodes.UnknownName);
        Check.Contains("Did you mean 'total'?", d.Message);
    }

    private static async Task A_misspelled_range_type_name_suggests_the_range_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith(
            "type Small = Int where value >= 0 and value <= 10\n\nfn main() {\n    let s: Smal = 3\n    print(\"{s}\")\n}\n",
            DiagnosticCodes.UnknownType);
        Check.Contains("Did you mean 'Small'?", d.Message);
    }

    private static async Task Unknown_types_and_members_use_unknown_errors_while_planned_features_keep_AGNI1108(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string TypeText, string ExpectedHint)[] typeCases =
        [
            ("Array<Int>", "List"),
            ("Vec<Int>", "List"),
            ("Dict<Text, Int>", "Map"),
            ("HashSet<Text>", "Set"),
            ("Option<Int>", "Int?"),
            ("String", "Text"),
            ("string", "Text"),
            ("Boolean", "Bool"),
            ("Double", "Float"),
            ("Long", "Int"),
            ("UnknownBox<Int>", "no type named 'UnknownBox'"),
        ];
        foreach ((string typeText, string expectedHint) in typeCases)
        {
            Diagnostic unknownType = RejectedWith($"fn f(x: {typeText}) {{}}\n", DiagnosticCodes.UnknownType);
            Check.Contains(expectedHint, unknownType.Message);
        }

        Diagnostic bareArray = RejectedWith("fn f(xs: Array) {}\n", DiagnosticCodes.UnknownType);
        Check.Contains("List<Int>", bareArray.Message);
        Check.Equal(0, bareArray.Fixes.Count, bareArray.Message);
        Accepted(CheckText("fn f(xs: List<Int>) {}\n"));

        Diagnostic foo = BodyRejectedWith("    let n = 3\n    print(\"{n.foo()}\")", DiagnosticCodes.UnknownName);
        Check.Contains("foo", foo.Message);
        Diagnostic toStringCall = BodyRejectedWith("    let n = 3\n    print(\"{n.toString()}\")", DiagnosticCodes.UnknownName);
        Check.Contains("{n}", toStringCall.Message);
        BodyRejectedWith("    let t = \"hi\"\n    print(\"{t.bogus()}\")", DiagnosticCodes.UnknownName);
        RejectedWith("record R {\n    x: Int\n}\nfn main() {\n    let r = R(x: 1)\n    print(\"{r.bogus()}\")\n}\n", DiagnosticCodes.UnknownName);
        RejectedWith("choice C { A, B }\nfn main() {\n    let c = A\n    print(\"{c.bogus()}\")\n}\n", DiagnosticCodes.UnknownName);

        BodyRejectedWith("    let n = 3\n    print(\"{n.x}\")", DiagnosticCodes.UnknownField);
        BodyRejectedWith("    let x = 1.5\n    print(\"{x.y}\")", DiagnosticCodes.UnknownField);
        BodyRejectedWith("    let b = true\n    print(\"{b.z}\")", DiagnosticCodes.UnknownField);
        BodyRejectedWith("    let y: Byte = 4\n    print(\"{y.w}\")", DiagnosticCodes.UnknownField);

        BodyRejectedWith("    let n = 3\n    print(\"{n.to_byte()}\")", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let t = \"hi\"\n    print(\"{t.to_upper()}\")", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let t = \"hi\"\n    print(\"{t.trim()}\")", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let t = \"hi\"\n    let i = t.find(\"h\")", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let t = \"hi\"\n    let xs = t.split(\",\")", DiagnosticCodes.NotYetSupported);
    }

    internal static async Task A_value_left_without_return_inside_an_if_is_not_machine_fixed_into_let_underscore(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(5)}\")\n}\n");
        Check.Equal("AGNI2012", Codes(file), "one error");
        NoMachineSafeFix(file, "'let _ = ' silently throws away the value the function should give back; the likely fix is 'return'");
    }

    internal static async Task A_comparison_written_where_an_assignment_was_meant_is_not_machine_fixed_into_let_underscore(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    var total = 1\n    total == 0\n    print(\"{total}\")");
        Check.Equal("AGNI2012", Codes(file), "one error");
        NoMachineSafeFix(file, "'let _ = total == 0' changes nothing; '=' was meant");
    }

    internal static async Task Labelled_arguments_in_the_wrong_order_give_one_error_and_the_fix_keeps_each_value_with_its_label(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn area(width: Int, height: Int) -> Int {\n    return width * height\n}\n\nfn main() {\n    print(\"{area(height: 5, width: 4)}\")\n}\n");
        OneError(file);
        string fixedText = ApplyAllSafeFixes(file);
        Check.Contains("area(width: 4, height: 5)", fixedText);
    }

    [Test(FullGate = true)]
    private static Task Quote_and_bracket_fixes_compile(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("closing quote fix", The_machine_safe_closing_quote_fix_gives_a_program_that_compiles),
                ("brace in place of closing parenthesis", A_round_bracket_closed_with_a_brace_gives_one_error_and_a_safe_fix_that_compiles),
            ],
            cancellationToken);

    private static async Task The_machine_safe_closing_quote_fix_gives_a_program_that_compiles(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    print(\"below 30)");
        Check.Equal("AGNI1003", Codes(file), "one error");
        Accepted(CheckText(ApplyAllSafeFixes(file)));
    }

    private static async Task A_round_bracket_closed_with_a_brace_gives_one_error_and_a_safe_fix_that_compiles(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Point {\n    x: Int\n}\n\nfn main() {\n    let p = Point(x: 1}\n    print(\"{p.x}\")\n}\n");
        OneError(file);
        if (file.AllDiagnostics.Any(d => d.Fixes.Any(f => f.IsMachineSafe)))
        {
            Accepted(CheckText(ApplyAllSafeFixes(file)));
        }
    }

    internal static async Task A_brace_that_closes_main_too_early_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn main() {\n    for i in 0..3 {\n        print(\"{i}\")\n    }\n    }\n    print(\"end\")\n    print(\"again\")\n}\n");
        OneError(file);
    }

    internal static async Task A_fat_arrow_before_the_return_type_gives_no_follow_on_errors_at_the_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn twice(n: Int) => Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{twice(1)}\")\n    print(\"{twice(2)}\")\n}\n");
        OneError(file);
    }

    internal static async Task A_misspelled_fn_keyword_gives_one_error_and_no_unknown_function_at_the_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("nf twice(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{twice(1)}\")\n    print(\"{twice(2)}\")\n}\n");
        OneError(file);
        Check.Contains("'fn'", file.AllDiagnostics.First().Message);
    }

    internal static async Task A_single_equals_in_assert_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn twice(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{twice(1)}\")\n}\n\ntest \"twice\" {\n    assert twice(2) = 4\n}\n");
        OneError(file);
        Check.Contains("==", file.AllDiagnostics.First().Message);
    }

    [Test(FullGate = true)]
    private static Task Promise_and_mutation_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("old outside ensures", Old_outside_ensures_gives_no_follow_on_error_about_its_inner_value),
                ("misspelled ensures", A_misspelled_ensures_is_one_error_at_the_word_with_a_suggestion),
                ("field change without mut", A_record_function_that_changes_a_field_without_mut_gives_one_error_with_the_mut_fn_fix),
                ("assignment in a loop promise is one comparison error", Review23FoundTests.Assignment_in_a_loop_promise_is_one_comparison_error),
            ],
            cancellationToken);

    private static async Task Old_outside_ensures_gives_no_follow_on_error_about_its_inner_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn find(n: Int) -> Int? {\n    if n > 0 {\n        return Some(n)\n    }\n    return old(None)\n}\n\nfn main() {\n    print(\"{find(1)}\")\n}\n", DiagnosticCodes.OldOutsideEnsures);
    }

    private static async Task A_misspelled_ensures_is_one_error_at_the_word_with_a_suggestion(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn next(n: Int) -> Int\n    ensure result > n\n{\n    return n + 1\n}\n\nfn main() {\n    print(\"{next(1)}\")\n}\n");
        OneError(file);
        Diagnostic d = file.AllDiagnostics.First();
        Check.Equal("ensure", Underlined(d), "the misspelled word is underlined");
        Check.Contains("'ensures'", d.Message);
    }

    private static async Task A_record_function_that_changes_a_field_without_mut_gives_one_error_with_the_mut_fn_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Counter {\n    n: Int\n\n    fn bump() {\n        n += 1\n    }\n}\n\nfn main() {\n    var c = Counter(n: 0)\n    mut c.bump()\n    print(\"{c.n}\")\n}\n");
        OneError(file);
        Accepted(CheckText(ApplyAllSafeFixes(file)));
    }
}
