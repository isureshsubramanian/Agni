using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class Review23FoundTests
{
    private static void VerifyDiagnostic(
        string text, DiagnosticCodeInfo code, int? expectedLine = null, int? expectedColumn = null, string? repairedText = null)
    {
        CheckedFile file = CheckText(text);
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        var failures = new List<string>();
        if (errors.Length != 1 || errors[0].Code != code.Code)
        {
            failures.Add($"Expected exactly one {code.Code}, got:\n{DiagnosticText.Format(errors)}");
        }

        if (expectedLine is int line && !errors.Any(d => d.Location.Start.Line == line))
        {
            failures.Add($"Expected an error on line {line}.");
        }

        if (expectedColumn is int column && !errors.Any(d => d.Location.Start.Column == column))
        {
            failures.Add($"Expected an error in column {column}.");
        }

        bool repairFound = false;
        foreach (Diagnostic diagnostic in file.AllDiagnostics)
        {
            foreach (SuggestedFix fix in diagnostic.Fixes.Where(f => f.IsMachineSafe))
            {
                var isolated = new Diagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Location, fixes: [fix]);
                FixResult result = FixApplier.Apply(file.Tree.File, [isolated]);
                if (!result.Succeeded || result.AppliedFixes != 1)
                {
                    failures.Add($"Safe fix '{fix.Title}' did not apply.");
                    continue;
                }

                Diagnostic[] remaining = [.. CheckText(result.Text).AllDiagnostics.Where(d => d.Severity == Severity.Error)];
                if (remaining.Length != 0)
                {
                    failures.Add($"Safe fix '{fix.Title}' left errors:\n{DiagnosticText.Format(remaining)}");
                }

                repairFound |= repairedText is not null && result.Text.Contains(repairedText, StringComparison.Ordinal);
            }
        }

        if (repairedText is not null && !repairFound)
        {
            failures.Add($"Expected a safe fix producing '{repairedText}'.");
        }

        Check.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal static async Task Assignment_in_a_loop_promise_is_one_comparison_error(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                while false
                    invariant 1 = 1
                {
                }
            }
            """ + "\n",
            DiagnosticCodes.UnexpectedToken);
    }

    [Test(FullGate = true)]
    private static Task Branch_and_match_recovery(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("missing inner brace and outer return", A_missing_inner_brace_does_not_make_the_outer_return_unreachable),
                ("missing match opener does not report each arm", A_missing_match_opener_does_not_report_each_arm),
                ("missing pattern opener does not offer a case rename", A_missing_pattern_opener_does_not_offer_a_case_rename),
                ("stray else before a binding does not lose the binding", A_stray_else_before_a_binding_does_not_lose_the_binding),
                ("missing return before if", A_missing_return_before_if_does_not_report_unused_arm_values),
                ("reachability after a missing match arm", A_missing_match_arm_does_not_make_following_code_unreachable),
                ("missing return points to the expression that needs it", A_missing_return_points_to_the_expression_that_needs_it),
                ("semicolon before a for body", A_semicolon_before_a_for_body_can_be_deleted),
                ("balanced braces report one error and never offer a brace fix", Balanced_braces_report_one_error_without_brace_fixes),
            ],
            cancellationToken);

    private static async Task A_missing_inner_brace_does_not_make_the_outer_return_unreachable(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f() -> Int {
                if true {
                    return 1

                return 2
            }
            """ + "\n",
            DiagnosticCodes.MissingClosingBracket);
    }

    private static async Task A_missing_match_opener_does_not_report_each_arm(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                match true 
                    true => print("yes")
                    false => print("no")
                }
            }
            """ + "\n",
            DiagnosticCodes.MissingToken);
    }

    private static async Task A_missing_pattern_opener_does_not_offer_a_case_rename(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                let x: Int? = Some(1)
                match x {
                    Somen) => print("{n}")
                    None => print("no")
                }
            }
            """ + "\n",
            DiagnosticCodes.MissingToken);
    }

    [Test(FullGate = true)]
    private static Task Delimiters_preserve_surrounding_syntax(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("safe call closer preserves the question mark on the call", A_safe_call_closer_preserves_the_question_mark_on_the_call),
                ("safe call closer preserves the receiver of unwrap", A_safe_call_closer_preserves_the_receiver_of_unwrap),
                ("safe constructor closer preserves the next list element", A_safe_constructor_closer_preserves_the_next_list_element),
                ("safe quote fix preserves the following argument", A_safe_quote_fix_preserves_the_following_argument),
                ("number spelling after a dot", A_number_spelling_fix_after_a_dot_does_not_leave_bad_syntax),
            ],
            cancellationToken);

    private static async Task A_safe_call_closer_preserves_the_question_mark_on_the_call(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(n: Int) -> Int? {
                return Some(n)
            }
            fn g() -> Int? {
                let n = f(1?
                return Some(n)
            }
            """ + "\n",
            DiagnosticCodes.MissingClosingBracket, expectedLine: 5, expectedColumn: 16, repairedText: "let n = f(1)?");
    }

    private static async Task A_safe_call_closer_preserves_the_receiver_of_unwrap(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(n: Int) -> Int? {
                return Some(n)
            }
            fn g() -> Int {
                return f(1.unwrap()
            }
            """ + "\n",
            DiagnosticCodes.MissingClosingBracket, expectedLine: 5, expectedColumn: 15, repairedText: "return f(1).unwrap()");
    }

    private static async Task A_safe_constructor_closer_preserves_the_next_list_element(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            record R {
                n: Int
            }
            fn main() {
                let rs = [R(n: 1, R(n: 2)]
                print("{rs.length}")
            }
            """ + "\n",
            DiagnosticCodes.MissingClosingBracket, expectedLine: 5, expectedColumn: 21, repairedText: "[R(n: 1), R(n: 2)]");
    }

    [Test(FullGate = true)]
    private static Task Call_and_list_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("extra argument does not also report a type mismatch", An_extra_argument_does_not_also_report_a_type_mismatch),
                ("extra record argument", An_extra_record_argument_is_one_error_and_has_no_incomplete_safe_fix),
                ("unknown callee with an empty list", An_unknown_callee_does_not_report_its_contextually_typed_empty_list),
                ("ownership markers on swapped arguments", Swapped_arguments_keep_the_ownership_marker_with_its_value),
                ("wrong list annotation is one error at the list type", A_wrong_list_annotation_is_one_error_at_the_list_type),
            ],
            cancellationToken);

    private static async Task An_extra_argument_does_not_also_report_a_type_mismatch(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                print(0, "hi")
            }
            """ + "\n",
            DiagnosticCodes.WrongArgumentCount);
    }

    private static async Task An_extra_record_argument_is_one_error_and_has_no_incomplete_safe_fix(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            record R {
                n: Int
            }
            fn main() {
                let r = R(0, n: 1)
                print("{r.n}")
            }
            """ + "\n",
            DiagnosticCodes.FieldsNotGiven);
    }

    private static async Task A_stray_else_before_a_binding_does_not_lose_the_binding(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        foreach (string keyword in new[] { "let", "var" })
        {
            string text = $$"""
                fn main() {
                    else {{keyword}} n = 1
                    print("{n}")
                }
                """ + "\n";
            VerifyDiagnostic(text, DiagnosticCodes.ExpectedStatement, expectedLine: 2, expectedColumn: 5);
            Check.Equal(text, CheckText(text).Tree.Rebuild());
        }
    }

    private static async Task A_missing_return_before_if_does_not_report_unused_arm_values(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(b: Bool) -> Int {
                if b {
                    1
                } else {
                    0
                }
            }
            """ + "\n",
            DiagnosticCodes.MissingReturn, expectedLine: 2);
    }

    private static async Task A_safe_quote_fix_preserves_the_following_argument(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(t: Text, n: Int) {
                print("{t} {n}")
            }
            fn main() {
                f("x, 1)
            }
            """ + "\n",
            DiagnosticCodes.TextNotClosed, repairedText: "f(\"x\", 1)");
    }

    [Test(FullGate = true)]
    private static Task Declaration_and_keyword_typos(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("field declaration typo is reported at the field only", A_field_declaration_typo_is_reported_at_the_field_only),
                ("misspelled choice keyword does not lose its cases", A_misspelled_choice_keyword_does_not_lose_its_cases),
                ("parameter declaration typo", A_parameter_typo_is_reported_at_the_declaration_with_one_fix),
                ("misspelled loop quantifier does not lose the loop body", A_misspelled_loop_quantifier_does_not_lose_the_loop_body),
            ],
            cancellationToken);

    private static async Task A_field_declaration_typo_is_reported_at_the_field_only(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            record R {
                nz: Int
                fn get() -> Int {
                    return n
                }
            }
            fn main() {
                let r = R(n: 1)
                print("{r.get()}")
            }
            """ + "\n",
            DiagnosticCodes.UnknownName, expectedLine: 2);
    }

    private static async Task A_misspelled_choice_keyword_does_not_lose_its_cases(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            choicez C { A, B }
            fn main() {
                let c = A
                print("{c}")
            }
            """ + "\n",
            DiagnosticCodes.ExpectedItem);
    }

    private static async Task A_missing_match_arm_does_not_make_following_code_unreachable(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(b: Bool) -> Int {
                match b {
                    true => return 1
                }
                print("later")
                return 0
            }
            """ + "\n",
            DiagnosticCodes.MissingCase);
    }

    private static async Task A_missing_return_points_to_the_expression_that_needs_it(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f() -> Int {
                1
            }
            """ + "\n",
            DiagnosticCodes.MissingReturn, expectedLine: 2);
    }

    private static async Task A_parameter_typo_is_reported_at_the_declaration_with_one_fix(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(nz: Int) -> Int {
                return n
            }
            fn main() {
                print("{f(n: 1)}")
            }
            """ + "\n",
            DiagnosticCodes.UnknownName, expectedLine: 1);
    }

    private static async Task An_unknown_callee_does_not_report_its_contextually_typed_empty_list(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(xs: List<Int>) -> Int {
                return xs.length
            }
            fn main() {
                print("{fz([])}")
            }
            """ + "\n",
            DiagnosticCodes.UnknownName);
    }

    private static async Task Swapped_arguments_keep_the_ownership_marker_with_its_value(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(n: Int, owned xs: List<Int>) {
                print("{n} {xs.length}")
            }
            fn main() {
                let xs = [1]
                f(owned xs, 0)
            }
            """ + "\n",
            DiagnosticCodes.TypeMismatch, expectedLine: 6, expectedColumn: 7, repairedText: "f(0, owned xs)");
    }

    private static async Task A_wrong_list_annotation_is_one_error_at_the_list_type(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                let xs: List<Text> = [1, 2]
                print("{xs.length}")
            }
            """ + "\n",
            DiagnosticCodes.TypeMismatch, expectedLine: 2, expectedColumn: 18);
    }

    private static async Task A_number_spelling_fix_after_a_dot_does_not_leave_bad_syntax(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn main() {
                let n = false.5e20
                print("{n}")
            }
            """ + "\n",
            DiagnosticCodes.MalformedNumber);
    }

    private static async Task A_misspelled_loop_quantifier_does_not_lose_the_loop_body(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        VerifyDiagnostic(
            """
            fn f(xs: List<Int>) {
                while false
                    invariant existsz n in xs: n == 0
                {
                }
            }
            """ + "\n",
            DiagnosticCodes.UnexpectedToken, expectedLine: 3);
    }

    private static Task A_semicolon_before_a_for_body_can_be_deleted(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string header in new[] { "n in [1]", "n in 0..3", "(k, n) in [1: 2]" })
        {
            string source = $"fn main() {{\n    for {header}; {{\n        print(\"{{n}}\")\n    }}\n}}\n";
            Diagnostic semicolon = RejectedWith(source, DiagnosticCodes.SemicolonNotUsed);
            Check.Equal("Delete the semicolon", semicolon.Fixes.Single().Title);
            Accepted(CheckText(source.Replace(";", string.Empty, StringComparison.Ordinal)));
        }

        return Task.CompletedTask;
    }

    private static async Task Balanced_braces_report_one_error_without_brace_fixes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        (string Label, string Source, int ExpectedErrorCount)[] balancedCases =
        [
            ("inline fn with untyped parameter and fat arrow",
                "fn each(xs: List<Int>, f: fn(Int) -> Int) {}\nfn main() {\n    let xs = [1, 2]\n    each(xs, fn(x) => x + 1)\n}\nfn other() {\n    print(\"a\")\n}\n",
                1),
            ("inline fn with typed parameter and fat arrow",
                "fn each(xs: List<Int>, f: fn(Int) -> Int) {}\nfn main() {\n    let xs = [1, 2]\n    each(xs, fn(x: Int) => x + 1)\n}\n",
                1),
            ("inline if-then-else expression",
                "fn main() {\n    let x = 5\n    let t = if x > 3 then 1 else 2\n    print(\"{t}\")\n}\n",
                1),
            ("C-style for loop",
                "fn main() {\n    for (var i = 0; i < 10; i++) {\n        print(\"{i}\")\n    }\n}\n",
                1),
            ("braceless if and while lines",
                "fn main() {\n    var x = 3\n    if x > 0 print(\"hi\")\n    while x > 0 x -= 1\n}\n",
                2),
        ];

        foreach ((string label, string source, int expectedErrorCount) in balancedCases)
        {
            CheckedFile file = CheckText(source);
            Check.Equal(source, file.Tree.Rebuild(), label + ": lossless syntax tree");
            Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
            Check.Equal(expectedErrorCount, errors.Length, label + ":\n" + DiagnosticText.Format(errors));
            Check.True(errors.All(d => d.Code != DiagnosticCodes.MissingClosingBracket.Code), label + ": no AGNI1103");
            bool hasBraceEdit = errors.Any(d => d.Fixes.Any(f => f.Edits.Any(e =>
                e.Replacement.Contains('{', StringComparison.Ordinal) || e.Replacement.Contains('}', StringComparison.Ordinal))));
            Check.True(!hasBraceEdit, label + ": no brace fix when braces balance");
        }

        (string Source, int Count)[] missingOpenCases =
        [
            ("fn main() {\n    if true print(\"x\") }\n    print(\"y\")\n}\n", 1),
            ("fn main() {\n    let f = fn(a: Int) -> Int a + 1 }\n    print(\"y\")\n}\n", 1),
            ("fn main()\n    print(\"x\")\n", 1),
            ("test \"a\"\n    assert true\n", 1),
            ("fn main() {\n    if true\n        print(\"x\")\n    else if false\n        print(\"y\")\n    else\n        print(\"z\")\n}\n", 2),
        ];
        foreach ((string source, int count) in missingOpenCases)
        {
            CheckedFile file = CheckText(source);
            Check.Equal(source, file.Tree.Rebuild(), "lossless syntax tree");
            Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
            Check.Equal(count, errors.Length, DiagnosticText.Format(errors));
            Check.True(errors.All(d => d.Code == DiagnosticCodes.MissingToken.Code), DiagnosticText.Format(errors));
        }

        CheckedFile unclosed = CheckText("fn main() {\n    if true {\n        if true {\n            print(\"x\")\n        }\n}\n");
        Diagnostic missingClose = Only(unclosed, DiagnosticCodes.MissingClosingBracket);
        Check.True(missingClose.Fixes.Any(f => f.Edits.Any(e => e.Replacement.Contains('}', StringComparison.Ordinal))), "real missing brace keeps its Add '}' fix");
    }
}
