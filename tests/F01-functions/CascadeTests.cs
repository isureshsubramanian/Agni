using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CascadeTests
{
    [Test(Smoke = true)]
    private static async Task A_comparison_chain_in_an_if_gives_only_the_chain_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = OnlyError(CheckBody("let a = 1\nlet b = 2\nlet c = 3\nif a < b < c {\n    print(\"yes\")\n}"), DiagnosticCodes.ComparisonsDoNotChain);
        Check.Equal("<", Underlined(d));
    }

    [Test]
    private static async Task A_range_chain_in_a_for_gives_only_the_chain_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = OnlyError(CheckBody("for i in 1..5..9 {\n    print(\"x\")\n}"), DiagnosticCodes.RangesDoNotChain);
        Check.Equal("..", Underlined(d));
    }

    [Test]
    private static async Task An_insert_left_open_gives_only_the_insert_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("let cents = 5\nlet message = \"total {cents\nprint(message)"), DiagnosticCodes.TextInsertNotClosed);
    }

    [Test]
    private static async Task A_text_left_open_inside_an_insert_gives_only_the_insert_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("let y = \"{zz\"\nprint(y)"), DiagnosticCodes.TextInsertNotClosed);
    }

    [Test(Smoke = true)]
    private static async Task A_text_left_open_in_a_call_gives_only_the_text_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("print(\"hello)"), DiagnosticCodes.TextNotClosed);
    }

    [Test]
    private static async Task A_broken_foreign_type_name_hides_errors_on_calls_to_its_bindings(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText("foreign \"System.{Math}\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    let m = Max(3, 9)\n    print(\"{m + \"a\"}\")\n}\n"),
            DiagnosticCodes.ForeignNeedsTypeName);
    }

    [Test(Smoke = true)]
    private static async Task A_value_left_broken_makes_later_uses_quiet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("let x = 1 +\nlet y = x * 2\nlet z: Text = y\nprint(z)"), DiagnosticCodes.ExpectedExpression);
        OnlyError(CheckBody("let x = (1 + 2\nlet y = x + \"a\"\nprint(\"{y}\")"), DiagnosticCodes.MissingClosingBracket);
        OnlyError(CheckBody("let x = zz\nlet y = x + 1\nlet z: Text = y\nprint(z)"), DiagnosticCodes.UnknownName);
    }

    [Test]
    private static async Task A_syntax_error_hides_type_errors_in_the_same_statement(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("var total = 0\ntotal + 1 = 3 + \"a\""), DiagnosticCodes.CannotAssign);
        OnlyError(CheckBody("let Total = 1 < 2 < 3\nlet v = Total + 1"), DiagnosticCodes.ComparisonsDoNotChain);
        OnlyError(CheckBody("let v = if 1 < 2 < 3 { 1 } else { 2 }\nlet w = v + \"a\""), DiagnosticCodes.ComparisonsDoNotChain);
    }

    [Test]
    private static async Task A_broken_function_header_reports_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(a: Int -> Int {\n    return a + 1\n}\n");
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(file));
    }

    [Test]
    private static async Task A_reserved_name_on_a_declaration_gives_one_error_however_often_it_is_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn work(n: Int) -> Result<Nothing, Text> {\n    var result: Result<Nothing, Text> = Ok()\n    if n > 1 {\n        result = Err(\"big\")\n    }\n    return result\n}\n");
        Check.Equal("AGNI1102", ErrorCodes(file));
    }

    [Test(Smoke = true)]
    private static async Task Two_independent_mistakes_still_give_two_errors(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let a = 1 < 2 < 3\nprint(\"hello)\nlet b = totl\nif 1 < 2 < 3 {\n    print(qq)\n}");
        Check.Equal(
            string.Join(
                ",",
                DiagnosticCodes.TextNotClosed.Code,
                DiagnosticCodes.ComparisonsDoNotChain.Code,
                DiagnosticCodes.ComparisonsDoNotChain.Code,
                DiagnosticCodes.UnknownName.Code,
                DiagnosticCodes.UnknownName.Code),
            ErrorCodes(file));
    }

    [Test]
    private static async Task A_line_ending_in_a_broken_operator_does_not_swallow_the_next_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("var c = 1\nc++\nprint(\"x\")"), DiagnosticCodes.ExpectedExpression);
        CheckedFile file = CheckBody("var c = 1\nlet a = true\nlet b = false\nc++\nif a && b {\n    print(\"x\")\n}");
        Check.Equal(DiagnosticCodes.ExpectedExpression.Code + "," + DiagnosticCodes.ExpectedExpression.Code, ErrorCodes(file));
    }

    [Test]
    private static async Task Each_promise_line_reports_on_its_own(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= result\n    ensures old(old(n)) <= result\n{\n    return n\n}\n");
        Check.Equal(DiagnosticCodes.ResultOutsideEnsures.Code + "," + DiagnosticCodes.OldOutsideEnsures.Code, ErrorCodes(file));
    }

    [Test]
    private static async Task A_foreign_block_missing_its_close_brace_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(CheckText("foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\n")));
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    [Test]
    private static async Task A_test_name_left_open_does_not_also_break_the_fixed_name_rule(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.TextInsertNotClosed.Code, ErrorCodes(CheckText("test \"adds {\n    print(\"x\")\n}\n")));
        Check.Equal(DiagnosticCodes.TextInsertNotClosed.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("test \"adds {\n    print(\"x\")\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    [Test]
    private static async Task A_broken_type_is_not_also_reported_as_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.MissingToken.Code, ErrorCodes(CheckText("fn f(a: List<Int) {\n}\n")));
        Check.Equal(DiagnosticCodes.MissingToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f(a: List<Int) {\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    [Test]
    private static async Task A_broken_parameter_list_of_main_is_not_also_checked_for_its_shape(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(CheckText("fn main(a: Int {\n}\n")));
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn main(a: Int {\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    [Test]
    private static async Task A_broken_generic_list_is_not_also_reported_as_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.UnexpectedToken.Code, ErrorCodes(CheckText("fn f<T(a: Int) {\n}\n")));
        Check.Equal(DiagnosticCodes.UnexpectedToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f<T(a: Int) {\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    [Test]
    private static async Task A_broken_let_pattern_is_not_also_reported_as_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.UnexpectedToken.Code, ErrorCodes(CheckText("fn f() {\n    let (a, b = 1\n}\n")));
        Check.Equal(DiagnosticCodes.UnexpectedToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f() {\n    let (a, b = 1\n}\nfn later() {\n    print(nosuch)\n}\n")));
    }

    private static string ErrorCodes(CheckedFile file) =>
        string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code));

    private static Diagnostic OnlyError(CheckedFile file, DiagnosticCodeInfo code)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(
            errors.Length == 1 && errors[0].Code == code.Code,
            $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }
}
