using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class FuzzFoundTests
{
    [Test(FullGate = true)]
    private static async Task Formatting_a_match_with_a_stray_close_bracket_is_stable(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source = "fn f(a: Int) {\n    match a) {\n        1 => 2\n    }\n}\n";
        FormatResult first = Formatter.FormatText(Source);
        if (!first.IsFormatted)
        {
            return;
        }

        FormatResult second = Formatter.FormatText(first.Text);
        Check.True(second.IsFormatted, "the formatter's own output must not have a new syntax error:\n" + first.Text + "\n" + second.Reason);
        Check.Equal(first.Text, second.Text, "formatting twice gives the same text");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_close_bracket_after_a_not_yet_supported_match_is_a_syntax_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parser.Parse(new SourceFile("test.agni", "fn f(a: Int) {\n    match a) {\n        1 => 2\n    }\n}\n"));
        Check.True(
            tree.Diagnostics.Any(d => d.Code != DiagnosticCodes.NotYetSupported.Code),
            "the unmatched ')' is a mistake of its own and must not hide behind AGNI1108:\n" + DiagnosticText.Format(tree.Diagnostics));
    }

    [Test(FullGate = true)]
    private static async Task A_stray_word_in_a_function_header_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn twice x(a: Int) -> Int {\n    return a * 2\n}\n\nfn main() {\n    print(\"{twice(2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_token_in_a_parameter_list_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn add(a: Int \"b\" b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_parameter_with_type_and_name_swapped_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn f(a: Int, Text visits) -> Int {\n    return a\n}\n\nfn main() {\n    print(\"{f(1, 2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task Var_in_a_parameter_list_gives_one_error_and_never_an_empty_parameter_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn greet(name: Text, var visits: Int) {\n    print(\"{name} {visits}\")\n}\n\nfn main() {\n    greet(\"a\", visits: 1)\n}\n");
        Check.True(
            !file.AllDiagnostics.Any(d => d.Message.Contains("''", StringComparison.Ordinal)),
            "no message names an empty parameter:\n" + DiagnosticText.Format(file.AllDiagnostics));
        OneError(file);
    }

    [Test(FullGate = true)]
    private static async Task A_broken_foreign_header_gives_one_error_not_one_per_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("foreign 36 \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(1, 2)}\")\n    print(\"{Max(3, 4)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_value_after_the_last_return_is_not_also_a_missing_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn sign(n: Int) -> Int {\n    if n < 0 {\n        return -1\n    }\n    return 1 1\n}\n\nfn main() {\n    print(\"{sign(2)}\")\n}\n");
        Check.True(
            !file.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.MissingReturn.Code),
            "D-193: the function does end with 'return'; the broken line must not add AGNI2011:\n" + DiagnosticText.Format(file.AllDiagnostics));
        OneError(file);
    }

    [Test(FullGate = true)]
    private static async Task A_stray_exclamation_mark_in_a_condition_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn main() {\n    let n = 3\n    if n ! 2 {\n        print(\"x\")\n    }\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task Two_stray_values_on_one_assert_line_give_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn main() {\n    let a = 1\n    assert a == 1 \"x\" \"y\"\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_did_you_mean_fix_to_a_function_with_other_parameters_is_not_machine_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn label(n: Int) -> Text {\n    return \"a\"\n}\n\nfn main() {\n    print(label9())\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task The_comparison_chain_fix_keeps_a_space_before_and(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn main() {\n    let ok = 1 < 50<100\n    print(\"{ok}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task The_comparison_chain_fix_is_not_machine_safe_when_the_last_value_is_missing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn main() {\n    let s = 95\n    if s >= 90 < {\n        print(\"A\")\n    }\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task The_number_spelling_fix_never_gives_a_number_that_is_too_big(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn main() {\n    let x = 1E400\n    print(\"{x}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task The_rename_fix_for_a_function_named_like_a_type_leaves_the_types_alone(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn Int(n: Int) -> Int {\n    return n\n}\n\nfn main() {\n    print(\"{Int(1)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_doubled_fn_gives_one_error_and_keeps_the_function(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn fn flag(flags: Int, bit: Int) -> Bool {\n    return flags == bit\n}\n\nfn main() {\n    print(\"{flag(1, 2)}\")\n    print(\"{flag(3, 4)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_broken_function_name_does_not_make_every_call_unknown(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn factorial0.1 (n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(3)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_value_before_the_arrow_keeps_the_result_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn count(scores: Int, pass_mark: Int\"before\" -> Int {\n    if scores < pass_mark {\n        return 1\n    }\n    return 0\n}\n\nfn main() {\n    print(\"{count(1, 2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_word_before_a_parameter_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn average( Concat total: Int, count: Int) -> Float {\n    return total.to_float() / count.to_float()\n}\n\nfn main() {\n    print(\"{average(1, 2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_formatter_leaves_a_tree_with_skipped_text_alone(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree parsed = Parser.Parse(new SourceFile("test.agni", "fn main() {\n    let n = 3\n    if n ! 2 {\n        print(\"x\")\n    }\n}\n"));
        FormatResult result = Formatter.FormatWithReason(new SyntaxTree(parsed.File, parsed.Root, []));
        Check.True(!result.IsFormatted, "a tree with skipped or missing tokens is not formatted, even when no error was recorded");
    }

    [Test(FullGate = true)]
    private static async Task The_comparison_chain_fix_is_not_machine_safe_when_the_chain_goes_on(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SafeFixesCompile("fn is_passing(score: Int) -> Bool {\n    return score >= 50 < score <= 100\n}\n\nfn main() {\n    print(\"{is_passing(60)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_foreign_block_with_a_stray_text_instead_of_its_brace_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("foreign \"System.Math\" \"x\"\n    fn Max(a: Int, b: Int) -> Int\n    fn Abs(n: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(1, 2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_let_whose_name_became_a_broken_text_does_not_make_its_uses_unknown(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn main() -> Int {\n    let \"sum: { = 1 + 2\n    print(\"{failures} of 3 failed\")\n    return failures\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_open_brace_in_a_parameter_list_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn distance(x: Float{ , y: Float) -> Float {\n    return x + y\n}\n\nfn main() {\n    print(\"{distance(3.0, 4.0)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task An_arrow_inside_the_parameter_brackets_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("fn half(n: Int-> ) Int {\n    return n / 2\n}\n\nfn main() {\n    print(\"{half(10)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_foreign_text_that_never_closes_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("foreign \"System.Mat {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(1, 2)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static async Task A_foreign_block_with_no_brace_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OneError("foreign \"System.Math\"\n    fn Max(a: Int, b: Int) -> Int\n    fn Abs(n: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(1, 2)}\")\n}\n");
    }

    private static void OneError(string text) => OneError(CheckText(text));

    private static void OneError(CheckedFile file)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 1, "D-193: one mistake gives one error, but got:\n" + DiagnosticText.Format(errors));
    }

    private static void SafeFixesCompile(string text)
    {
        CheckedFile file = CheckText(text);
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 1, "the program has one mistake:\n" + DiagnosticText.Format(errors));
        if (!errors[0].Fixes.Any(f => f.IsMachineSafe))
        {
            return;
        }

        FixResult result = FixApplier.Apply(file.Tree.File, errors);
        Check.True(result.Succeeded, "fixes apply: " + string.Join("; ", result.Problems));
        CheckedFile after = CheckText(result.Text);
        Check.True(
            !after.HasErrors,
            "a machine-safe fix must give a program that checks:\n" + result.Text + "\n" + DiagnosticText.Format(after.AllDiagnostics));
    }
}
