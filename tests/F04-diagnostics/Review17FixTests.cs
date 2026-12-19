using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class Review17FixTests
{
    private static void OneError(CheckedFile file) =>
        Check.True(file.AllDiagnostics.Count() == 1, "one mistake gives one error (D-193), but got:\n" + DiagnosticText.Format(file.AllDiagnostics));

    private static void NoMachineSafeFix(CheckedFile file) =>
        Check.True(file.AllDiagnostics.All(d => d.Fixes.All(f => !f.IsMachineSafe)), "only a suggested fix:\n" + DiagnosticText.Format(file.AllDiagnostics));

    [Test(FullGate = true)]
    private static Task Name_diagnostics_and_rename_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("function declaration typo", A_misspelled_function_declaration_is_one_error_at_the_declaration),
                ("parameter misspelled at every use", A_misspelled_parameter_used_the_same_way_everywhere_is_one_error_at_the_parameter),
                ("name used once under another spelling", A_declaration_used_once_under_another_name_keeps_the_error_at_the_use),
                ("unknown name used several times is reported once", An_unknown_name_used_several_times_is_reported_once),
                ("parameter rename with named arguments", Review2FoundTests.A_machine_safe_parameter_rename_also_renames_the_named_arguments),
            ],
            cancellationToken);

    private static async Task A_misspelled_function_declaration_is_one_error_at_the_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn greeeting(name: Text) -> Text {\n    return \"hi {name}\"\n}\n\nfn main() {\n    print(greeting(\"a\"))\n    print(greeting(\"b\"))\n}\n");
        OneError(file);
        Diagnostic d = file.AllDiagnostics.First();
        Check.Equal("greeeting", Underlined(d), "the declaration is underlined (D-285)");
        Check.Contains("'greeting'", d.Message);
        Check.Equal(2, d.Related.Count, "both uses are shown");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    private static async Task A_misspelled_parameter_used_the_same_way_everywhere_is_one_error_at_the_parameter(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn take(ballance: Int, amount: Int) -> Int\n    requires amount <= balance\n{\n    return balance - amount\n}\n\nfn main() {\n    print(\"{take(ballance: 5, amount: 1)}\")\n}\n");
        OneError(file);
        Check.Equal("ballance", Underlined(file.AllDiagnostics.First()), "the parameter is underlined");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("take(balance: 5, amount: 1)", fixedText);
        Accepted(CheckText(fixedText));
    }

    private static async Task A_declaration_used_once_under_another_name_keeps_the_error_at_the_use(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn helper() -> Int {\n    return 1\n}\n\nfn main() {\n    print(\"{helpr()}\")\n}\n", DiagnosticCodes.UnknownName);
        Check.Equal("helpr", Underlined(d));
    }

    private static async Task An_unknown_name_used_several_times_is_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    print(\"{nothing_here}\")\n    print(\"{nothing_here}\")\n    print(\"{nothing_here}\")", DiagnosticCodes.UnknownName);
        Check.Contains("'nothing_here'", d.Message);
    }

    [Test(FullGate = true)]
    private static Task Assignment_and_return_suggestions(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("equality suggestion in condition", A_single_equals_in_a_condition_suggests_double_equals_without_fixing_it),
                ("comparison on its own line suggests an assignment", A_comparison_on_its_own_line_suggests_an_assignment),
                ("value left at the end of an if suggests return", A_value_left_at_the_end_of_an_if_suggests_return),
                ("missing return inside if", Review17FoundTests.A_value_left_without_return_inside_an_if_is_not_machine_fixed_into_let_underscore),
                ("comparison in place of assignment", Review17FoundTests.A_comparison_written_where_an_assignment_was_meant_is_not_machine_fixed_into_let_underscore),
                ("single equals in assert gives one error", Review17FoundTests.A_single_equals_in_assert_gives_one_error),
                ("D-172 discard of a valueless if", Review2FoundTests.D172_let_underscore_in_front_of_an_if_that_gives_nothing_is_AGNI2023_with_a_safe_fix),
            ],
            cancellationToken);

    private static async Task A_single_equals_in_a_condition_suggests_double_equals_without_fixing_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let total = 1\n    if total = 1 {\n        print(\"one\")\n    }");
        OneError(file);
        Check.Contains("'=='", file.AllDiagnostics.First().Message);
        Check.Equal("==", file.AllDiagnostics.First().Fixes.Single().Edits.Single().Replacement, "the suggestion writes '=='");
        NoMachineSafeFix(file);
    }

    private static async Task A_comparison_on_its_own_line_suggests_an_assignment(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    var total = 1\n    total == 0\n    print(\"{total}\")");
        Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
        Check.Contains("'='", d.Message);
        Check.Equal("=", d.Fixes[0].Edits.Single().Replacement, "the first suggestion writes '=' (D-286)");
    }

    private static async Task A_value_left_at_the_end_of_an_if_suggests_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn pick(n: Int) -> Int {\n    if n <= 1 {\n        1\n    }\n    return n\n}\n\nfn main() {\n    print(\"{pick(5)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
        Check.Equal("return ", d.Fixes[0].Edits.Single().Replacement, "the first suggestion writes 'return'");
        NoMachineSafeFix(file);
    }

    [Test(FullGate = true)]
    private static Task Ambiguous_or_unsafe_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("reordering arguments with calls", Reordering_labelled_arguments_that_call_functions_is_only_suggested),
                ("ambiguous closing bracket", A_missing_bracket_with_two_possible_places_is_only_suggested),
                ("frozen on a let that must become var is not removed", Frozen_on_a_let_that_must_become_var_is_not_removed),
                ("out-of-order labelled arguments", Review17FoundTests.Labelled_arguments_in_the_wrong_order_give_one_error_and_the_fix_keeps_each_value_with_its_label),
            ],
            cancellationToken);

    private static async Task Reordering_labelled_arguments_that_call_functions_is_only_suggested(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn area(width: Int, height: Int) -> Int {\n    return width * height\n}\n\nfn five() -> Int {\n    return 5\n}\n\nfn main() {\n    print(\"{area(height: five(), width: 4)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.ArgumentNameMismatch);
        Check.True(!d.Fixes.Single().IsMachineSafe, "moving a call changes the order things happen in");
    }

    private static async Task A_missing_bracket_with_two_possible_places_is_only_suggested(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] cases =
        [
            "fn gcd(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    assert gcd(0, 9 == 9\n}\n",
            "fn same(a: Bool, b: Bool) -> Bool {\n    return a == b\n}\n\nfn main() {\n    assert same(false, true == true\n}\n",
        ];
        foreach (string text in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile file = CheckText(text);
            Check.Equal("AGNI1103", Codes(file), "one error");
            NoMachineSafeFix(file);
        }
    }

    private static async Task Frozen_on_a_let_that_must_become_var_is_not_removed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Box {\n    n: Int\n}\n\nfn main() {\n    let b = Box(n: 1)\n    b.n = 2\n    let kept = frozen b\n    print(\"{kept.n}\")\n}\n");
        Check.Equal("AGNI2008", Codes(file), "only the change of the 'let' is reported");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("frozen b", fixedText);
    }

    [Test(FullGate = true)]
    private static Task Header_brace_and_keyword_recovery(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("header and brace mistakes give one error each", Header_and_brace_mistakes_give_one_error_each),
                ("keyword typo suggestions", Keyword_typos_suggest_the_keyword_and_hide_follow_on_errors),
                ("brace that closes main too early gives one error", Review17FoundTests.A_brace_that_closes_main_too_early_gives_one_error),
                ("fat arrow before return type", Review17FoundTests.A_fat_arrow_before_the_return_type_gives_no_follow_on_errors_at_the_calls),
                ("misspelled fn with later calls", Review17FoundTests.A_misspelled_fn_keyword_gives_one_error_and_no_unknown_function_at_the_calls),
            ],
            cancellationToken);

    private static async Task Header_and_brace_mistakes_give_one_error_each(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError(CheckText("fn double{n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{double(2)}\")\n}\n"));
        OneError(CheckText("fn main() (\n    print(\"a\")\n    print(\"b\")\n}\n"));
        OneError(CheckText("fn main() {\n{\n    print(\"a\")\n}\n"));
        OneError(CheckText("fn main() {\n    print(\"a\")\n}\n\ntest 7 {\n    assert 1 == 1\n}\n"));
        OneError(CheckText("fn clamp(n: Int, low: Int) -> Int\n    ensures result >= low low\n{\n    return n\n}\n\nfn main() {\n    print(\"{clamp(1, 0)}\")\n}\n"));
    }

    private static async Task Keyword_typos_suggest_the_keyword_and_hide_follow_on_errors(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile statement = CheckBody("    lett total = 1\n    print(\"{total}\")\n    print(\"{total}\")");
        OneError(statement);
        Check.Contains("'let'", statement.AllDiagnostics.First().Message);
        CheckedFile promise = CheckText("fn next(n: Int) -> Int\n    Requires n > 0\n{\n    return n + 1\n}\n\nfn main() {\n    print(\"{next(1)}\")\n}\n");
        OneError(promise);
        Check.Contains("'requires'", promise.AllDiagnostics.First().Message);
        CheckedFile record = CheckText("recorrd Point {\n    x: Int\n}\n\nfn main() {\n    let p = Point(x: 1)\n    print(\"{p.x}\")\n}\n");
        OneError(record);
        Check.Contains("'record'", record.AllDiagnostics.First().Message);
    }
}
