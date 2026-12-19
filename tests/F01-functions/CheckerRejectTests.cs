using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CheckerRejectTests
{
    [Test(Smoke = true)]
    private static async Task Type_mismatch_on_an_argument(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let x = double(\"two\")\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("\"two\"", Underlined(d));
        Check.Contains("Parameter 'n' of 'double' is Int, but this is Text", d.Message);
    }

    [Test]
    private static async Task Type_mismatch_on_return_and_let_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn f() -> Int {\n    return true\n}\n", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("let t: Text = 5", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Condition_must_be_bool(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("let n = 3\nwhile n {\n}", DiagnosticCodes.TypeMismatch);
        Check.Contains("condition of 'while' must be a Bool", d.Message);
        BodyRejectedWith("if 1 {\n}", DiagnosticCodes.TypeMismatch);
    }

    [Test(Smoke = true)]
    private static async Task Int_plus_float_is_rejected_with_both_conversions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f(count: Int, price: Float) -> Float {\n    return count * price\n}\n", DiagnosticCodes.IntAndFloatMixed);
        Check.Equal("*", Underlined(d));
        Check.Equal(2, d.Fixes.Count, "two fixes");
        Check.Contains("count.to_float()", d.Fixes[0].Title);
        Check.Contains("price.round()", d.Fixes[1].Title);
        Check.True(d.Fixes.All(f => !f.IsMachineSafe), "a conversion changes meaning, so it is never machine-safe");
    }

    [Test]
    private static async Task Mixed_numbers_in_a_let_type_suggest_to_float_with_brackets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("let a = 2\nlet x: Float = a + 1", DiagnosticCodes.IntAndFloatMixed);
        Check.Contains("(a + 1).to_float()", d.Fixes.Single().Title);
        Check.Equal(2, d.Fixes.Single().Edits.Count, "brackets are added around the sum");
        BodyRejectedWith("let a = 2\nlet b = 2.5\nlet c = a < b", DiagnosticCodes.IntAndFloatMixed);
    }

    [Test(Smoke = true)]
    private static async Task Unknown_name_suggests_the_close_one_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(total: Int) -> Int {\n    return totl + 1\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnknownName);
        Check.Equal("totl", Underlined(d));
        Check.Contains("Did you mean 'total'?", d.Message);
        Check.True(d.Fixes.Single().IsMachineSafe, "one very close name is machine-safe");
        string fixedText = ApplySafeFixes(file);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task Unknown_function_suggests_print(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("prnt(\"hi\")", DiagnosticCodes.UnknownName);
        Check.Contains("'print'", d.Message);
    }

    [Test]
    private static async Task Unknown_name_with_two_close_names_offers_no_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("let cat = 1\nlet car = 2\nlet x = cap", DiagnosticCodes.UnknownName);
        Check.Contains("'car', 'cat'", d.Message);
        Check.Equal(0, d.Fixes.Count, "no fix when two names are equally close");
    }

    [Test]
    private static async Task Name_is_unknown_before_its_let(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let x = y\nlet y = 1", DiagnosticCodes.UnknownName);
        BodyRejectedWith("if true {\n    let inner = 1\n}\nlet x = inner", DiagnosticCodes.UnknownName);
    }

    [Test]
    private static async Task Unknown_type_suggests_the_built_in(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f(n: Itn) {\n}\n", DiagnosticCodes.UnknownType);
        Check.Contains("'Int'", d.Message);
    }

    [Test(Smoke = true)]
    private static async Task Missing_return_after_if_without_else(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn sign(n: Int) -> Int {\n    if n < 0 {\n        return -1\n    }\n}\n", DiagnosticCodes.MissingReturn);
        Check.Equal("sign", Underlined(d));
        Check.Contains("Function 'sign' says it gives back Int", d.Message);
    }

    [Test]
    private static async Task Missing_return_in_a_nested_if_else_branch(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "fn pick(a: Bool, b: Bool) -> Int {\n    if a {\n        if b {\n            return 1\n        } else {\n            print(\"no\")\n        }\n    } else {\n        return 3\n    }\n}\n",
            DiagnosticCodes.MissingReturn);
    }

    [Test]
    private static async Task Missing_return_after_a_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn f() -> Int {\n    while true {\n        return 1\n    }\n}\n", DiagnosticCodes.MissingReturn);
    }

    [Test]
    private static async Task Missing_return_before_a_final_value_offers_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    n * 2\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.MissingReturn);
        Check.True(d.Fixes.Single().IsMachineSafe, "adding return is safe when the type fits");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test(Smoke = true)]
    private static async Task Unused_result_of_a_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    double(4)\n}\n", DiagnosticCodes.UnusedResult);
        Check.Equal("double(4)", Underlined(d));
        Check.Contains("The result of 'double' (Int) is not used", d.Message);
        Check.Equal("let _ = ", d.Fixes.Single().Edits.Single().Replacement, "the fix writes 'let _ = ' in front");
        Check.True(!d.Fixes.Single().IsMachineSafe, "'let _ = ' is only suggested; 'return' or something else may be meant (D-294)");
    }

    [Test]
    private static async Task Unused_value_that_is_not_a_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let a = 1\na + 1", DiagnosticCodes.UnusedResult);
    }

    [Test]
    private static async Task Duplicate_function_names_the_first_one(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f() {\n}\nfn f(n: Int) {\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
        Check.Equal(3, d.Location.Start.Line);
        Check.Equal(1, d.Related.Single().Location.Start.Line);
        RejectedWith("fn print(t: Text) {\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
    }

    [Test]
    private static async Task Shadowing_inside_a_function_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn f(n: Int) {\n    if true {\n        let n = 2\n    }\n}\n", DiagnosticCodes.NameAlreadyUsed);
        BodyRejectedWith("let x = 1\nfor x in 0..3 {\n}", DiagnosticCodes.NameAlreadyUsed);
        RejectedWith("fn g(a: Int, a: Int) {\n}\n", DiagnosticCodes.NameAlreadyUsed);
        RejectedWith("fn total() {\n}\nfn main() {\n    let total = 1\n}\n", DiagnosticCodes.NameAlreadyUsed);
    }

    [Test]
    private static async Task Assigning_to_a_let_offers_var_as_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let count = 0\ncount = 1\ncount += 2");
        Check.Equal("AGNI2008", Codes(file), "a let changed in two places is one error at the first change (D-295)");
        Check.True(file.Diagnostics[0].Fixes.Single().IsMachineSafe, "let to var is safe");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task Parameters_and_loop_values_cannot_be_changed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f(n: Int) {\n    n = 2\n}\n", DiagnosticCodes.CannotChange);
        Check.Equal(0, d.Fixes.Count, "no fix for a parameter");
        BodyRejectedWith("for i in 0..3 {\n    i += 1\n}", DiagnosticCodes.CannotChange);
    }

    [Test]
    private static async Task Assigning_a_different_type_to_a_var(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("var name = \"a\"\nname = 3", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Wrong_argument_count(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\nfn main() {\n    let x = add(1)\n}\n", DiagnosticCodes.WrongArgumentCount);
        Check.Contains("'add' takes 2 arguments (a: Int, b: Int), but this call gives 1", d.Message);
    }

    [Test]
    private static async Task Calling_a_value_is_not_a_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let n = 1\nlet m = n(2)", DiagnosticCodes.NotAFunction);
    }

    [Test]
    private static async Task Operators_need_the_right_types(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("let t = \"a\" + \"b\"", DiagnosticCodes.OperatorNotForType);
        Check.Contains("Text is not joined with '+'", d.Message);
        BodyRejectedWith("let b = 1 and true", DiagnosticCodes.OperatorNotForType);
        BodyRejectedWith("let b = not 3", DiagnosticCodes.OperatorNotForType);
        BodyRejectedWith("let b = true < false", DiagnosticCodes.OperatorNotForType);
        BodyRejectedWith("let b = true & false", DiagnosticCodes.OperatorNotForType);
    }

    [Test]
    private static async Task Equality_needs_the_same_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let b = 1 == \"1\"", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task If_branches_must_agree_and_need_an_else(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let x = if true {\n    1\n} else {\n    \"one\"\n}", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("let x = if true {\n    1\n}", DiagnosticCodes.IfWithoutElseHasNoValue);
    }

    [Test]
    private static async Task Print_takes_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("print(42)", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Capitalised_function_and_value_names_are_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn Double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let x = Double(2)\n    print(\"{x}\")\n}\n", DiagnosticCodes.NameStyle);
        Check.Equal("Double", Underlined(d));
        BodyRejectedWith("let Total = 1\nprint(\"{Total}\")", DiagnosticCodes.NameStyle);
    }

    [Test]
    private static async Task Break_outside_a_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("break", DiagnosticCodes.OutsideLoop);
    }

    [Test]
    private static async Task Wrong_argument_label_has_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(count: Int) {\n}\nfn main() {\n    f(amount: 3)\n}\n");
        Only(file, DiagnosticCodes.ArgumentNameMismatch);
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task Unknown_name_does_not_cascade(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let x = missing + 1\nlet y = x * 2.0\nprint(\"{y}\")", DiagnosticCodes.UnknownName);
    }

    [Test]
    private static async Task Later_feature_constructs_give_exactly_one_diagnostic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let p = Point(x: 1)\nprint(p)", DiagnosticCodes.UnknownName);
        BodyRejectedWith("let n = 3\nlet m = n.length", DiagnosticCodes.NotYetSupported);
        RejectedWith("fn f(xs: Map<Int, Int>) -> Int {\n    var t = 0\n    for x in xs {\n        t += x\n    }\n    return t\n}\n", DiagnosticCodes.NotYetSupported);
        Accepted(CheckText("fn f(xs: Map<Int, Int>) {\n    for (k, v) in xs { print(\"{k} {v}\") }\n}\n"));
        Accepted(CheckText("fn f(xs: List<Int>) -> Int {\n    return match xs {\n        _ => 1\n    }\n}\n"));
        Accepted(CheckText("fn main() {\n    let xs: Set<Int> = Set([1, 2, 3])\n    let y = xs\n    print(\"{y}\")\n}\n"));
    }

    [Test]
    private static async Task For_over_a_plain_value_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("let n = 5\nfor x in n {\n}", DiagnosticCodes.CannotLoopOver);
        Check.Contains("a range 'a..b', a list or a set", d.Message);
    }

    [Test]
    private static async Task Every_checker_code_is_registered_in_range(CancellationToken cancellationToken)
    {
        await Task.Yield();
        DiagnosticCodeInfo[] mine = [.. DiagnosticCodes.All.Where(c => string.CompareOrdinal(c.Code, "AGNI2001") >= 0 && string.CompareOrdinal(c.Code, "AGNI2099") <= 0)];
        Check.Equal(27, mine.Length, "checker codes");
        Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "registry is well formed");
    }
}
