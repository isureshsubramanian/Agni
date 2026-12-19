using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class RulesCheckerTests
{
    [Test(Smoke = true)]
    private static async Task D120_capitalised_function_is_an_error_renamed_everywhere(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn Total() -> Int {\n    return 1\n}\nfn main() {\n    let t = Total()\n    print(\"{t}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Equal(Severity.Error, d.Severity);
        Check.Contains("Write 'total'", d.Message);
        Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
        Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the call");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D120_capitalised_values_are_renamed_to_lower_case_with_underscores(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let CountItems = 3\nprint(\"{CountItems}\")");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Contains("'count_items'", d.Fixes.Single().Title);
        Accepted(CheckText(ApplySafeFixes(file)));

        CheckedFile parameter = CheckText("fn twice(N: Int) -> Int {\n    return N * 2\n}\n");
        Accepted(CheckText(ApplySafeFixes(parameter)));
    }

    [Test]
    private static async Task D120_rename_is_only_a_suggestion_when_unclear(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic shouting = BodyRejectedWith("let ID = 3\nprint(\"{ID}\")", DiagnosticCodes.NameStyle);
        Check.Equal(0, shouting.Fixes.Count, "ID could be i_d or id");

        Diagnostic exported = RejectedWith(IntentLine + "pub fn Total() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
        Check.True(!exported.Fixes.Single().IsMachineSafe, "a public name may be used by other files");

        CheckedFile taken = CheckBody("let total = 1\nlet Total = 2\nprint(\"{total}{Total}\")");
        Diagnostic clash = taken.Diagnostics.Single(d => d.Code == DiagnosticCodes.NameStyle.Code);
        Check.True(!clash.Fixes.Single().IsMachineSafe, "'total' is already used");
    }

    [Test(Smoke = true)]
    private static async Task D120_lower_case_type_name_is_an_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(x: int) -> text {\n    return \"{x}\"\n}\n");
        Check.Equal("AGNI2002,AGNI2002", Codes(file));
        foreach (Diagnostic d in file.Diagnostics)
        {
            Check.Equal(Severity.Error, d.Severity);
            Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
        }

        Check.Equal("fn f(x: Int) -> Text {\n    return \"{x}\"\n}\n", ApplySafeFixes(file));
    }

    [Test(Smoke = true)]
    private static async Task D123_test_name_with_inserted_values_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("test \"adds {n}\" {\n}\n", DiagnosticCodes.TestNameNotFixed);
        Check.Equal("\"adds {n}\"", Underlined(d));
    }

    [Test(Smoke = true)]
    private static async Task D125_let_underscore_ignores_a_result(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let _ = double(4)\n    let _ = double(5)\n    let _: Int = 3\n}\n"));
    }

    [Test]
    private static async Task D125_unused_result_fix_writes_let_underscore(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    double(4)\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
        Check.Contains("let _ = ", d.Message);
        Check.True(d.Fixes.All(f => !f.IsMachineSafe), "'let _ = ' is a suggestion, never applied by itself (D-294)");
        Check.Equal("let _ = ", d.Fixes.Single().Edits.Single().Replacement, "the suggestion writes 'let _ = ' in front");
    }

    [Test]
    private static async Task D125_underscore_is_never_a_readable_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic read = BodyRejectedWith("let _ = 1\nprint(\"{_}\")", DiagnosticCodes.ExpectedExpression);
        Check.Contains("'_' is not a value", read.Message);
        Check.Equal("_", Underlined(read));
        BodyRejectedWith("let _ = 1\nlet y = _ + 1", DiagnosticCodes.ExpectedExpression);
        BodyRejectedWith("_(1)", DiagnosticCodes.ExpectedStatement);
        CheckedFile file = CheckBody("var _ = 1");
        Diagnostic d = Only(file, DiagnosticCodes.UnderscoreNotAName);
        Check.True(d.Fixes.Single().IsMachineSafe, "'var' becomes 'let'");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D137_underscore_is_allowed_as_a_loop_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("for _ in 0..3 {\n    print(\"hi\")\n}"));
        BodyRejectedWith("for _ in 0..3 {\n    print(\"{_}\")\n}", DiagnosticCodes.ExpectedExpression);
    }

    [Test(Smoke = true)]
    private static async Task D128_byte_converts_to_int_and_compares(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn widen(b: Byte) -> Int {\n    return b.to_int() + 1\n}\nfn less(a: Byte, b: Byte) -> Bool {\n    return a < b and a != b\n}\n");
        Accepted(file);
        Check.True(file.Functions[0].ReturnType == AgniType.IntType, "to_int gives an Int");
        BodyRejectedWith("let n = 3\nlet m = n.to_int()", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task D128_no_arithmetic_on_bytes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string expression in (string[])["a + b", "a * b", "a & b", "a << b", "-a", "~a"])
        {
            Diagnostic d = RejectedWith($"fn f(a: Byte, b: Byte) {{\n    let c = {expression}\n}}\n", DiagnosticCodes.OperatorNotForType);
            Check.Contains(".to_int()", d.Message);
        }
    }

    [Test(Smoke = true)]
    private static async Task D129_texts_are_not_ordered_with_less_than(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string op in (string[])["<", "<=", ">", ">="])
        {
            Diagnostic d = RejectedWith($"fn f(a: Text, b: Text) -> Bool {{\n    return a {op} b\n}}\n", DiagnosticCodes.OperatorNotForType);
            Check.Contains("compare_text", d.Message);
        }

        Accepted(CheckText("fn same(a: Text, b: Text) -> Bool {\n    return a == b\n}\n"));
    }

    [Test(Smoke = true)]
    private static async Task D130_main_shapes_that_are_allowed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn main() {\n}\n"));
        Accepted(CheckText("fn main() -> Int {\n    return 0\n}\n"));
        Accepted(CheckText("fn helper() {\n}\n"));
        Accepted(CheckText("async fn main() {\n}\n"));
    }

    [Test]
    private static async Task D130_main_with_parameters_or_another_result_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic parameters = RejectedWith("fn main(n: Int) {\n}\n", DiagnosticCodes.MainShape);
        Check.Equal("(n: Int)", Underlined(parameters));
        Diagnostic result = RejectedWith("fn main() -> Text {\n    return \"x\"\n}\n", DiagnosticCodes.MainShape);
        Check.Equal("-> Text", Underlined(result));
        RejectedWith("fn main() -> Float {\n    return 1.0\n}\n", DiagnosticCodes.MainShape);
    }

    [Test]
    private static async Task D130_two_mains_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn main() {\n}\nfn main() -> Int {\n    return 0\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
        Check.Contains("exactly one 'main'", d.Message);
        Check.Equal(1, d.Related.Count, "points to the first main");
    }

    [Test(Smoke = true)]
    private static async Task D133_two_tests_with_one_name_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("test \"adds\" {\n}\ntest \"other\" {\n}\ntest \"adds\" {\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.TestNameUsedTwice);
        Check.Equal(file.Tree.File.Text.LastIndexOf("\"adds\"", StringComparison.Ordinal), d.Location.Span.Start, "the second test");
        Check.Equal(5, d.Related.Single().Location.Span.Start, "points back to the first test");
    }

    [Test(Smoke = true)]
    private static async Task D134_arrow_nothing_is_an_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn log(n: Int) -> Nothing {\n    print(\"{n}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.NothingReturnWritten);
        Check.True(d.Fixes.Single().IsMachineSafe, "removing it is safe");
        string fixedText = ApplySafeFixes(file);
        Check.Equal("fn log(n: Int) {\n    print(\"{n}\")\n}\n", fixedText);
        Accepted(CheckText(fixedText));
        Only(CheckText("fn main() -> Nothing {\n}\n"), DiagnosticCodes.NothingReturnWritten);
    }

    [Test]
    private static async Task New_rule_codes_are_registered(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (DiagnosticCodeInfo code in (DiagnosticCodeInfo[])[DiagnosticCodes.LeadingZero, DiagnosticCodes.OneDeclarationPerLine, DiagnosticCodes.MainShape, DiagnosticCodes.NothingReturnWritten, DiagnosticCodes.TestNameNotFixed, DiagnosticCodes.TestNameUsedTwice, DiagnosticCodes.UnderscoreNotAName])
        {
            Check.True(DiagnosticCodes.Find(code.Code) == code, $"{code.Code} is registered");
        }

        Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "registry is well formed");
    }
}
