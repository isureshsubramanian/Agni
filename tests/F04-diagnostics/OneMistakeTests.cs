using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class OneMistakeTests
{
    private const string Area = "fn area(width: Int, height: Int) -> Int {\n    return width * height\n}\n\n";

    private static void OneError(CheckedFile file) =>
        Check.True(file.AllDiagnostics.Count() == 1, "one mistake gives one error (D-193), but got:\n" + DiagnosticText.Format(file.AllDiagnostics));

    private static void NoMachineSafeFix(CheckedFile file) =>
        Check.True(file.AllDiagnostics.All(d => d.Fixes.All(f => !f.IsMachineSafe)), "only a suggested fix:\n" + DiagnosticText.Format(file.AllDiagnostics));

    [Test]
    private static async Task An_unused_call_result_is_only_suggested_to_be_ignored(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    double(4)\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
        Check.Equal("let _ = ", d.Fixes.Single().Edits.Single().Replacement, "'let _ = ' is offered");
        NoMachineSafeFix(file);
    }

    [Test]
    private static async Task An_unused_call_result_of_the_return_type_also_suggests_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\n\nfn twice(n: Int) -> Int {\n    double(n)\n    return n + n\n}\n\nfn main() {\n    print(\"{twice(2)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
        Check.Contains("'return'", d.Message);
        Check.Contains("'let _ = '", d.Message);
        Check.SameItems(["return ", "let _ = "], d.Fixes.Select(f => f.Edits.Single().Replacement), "both are offered (D-294)");
        NoMachineSafeFix(file);
    }

    [Test]
    private static async Task A_parameter_added_to_a_function_is_one_error_at_the_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int, extra: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{double(1)}\")\n    print(\"{double(2)}\")\n    print(\"{double(3)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.WrongArgumentCount);
        Check.Equal("(n: Int, extra: Int)", Underlined(d), "the parameter list is underlined (D-295)");
        Check.Contains("all 3 calls give 1 argument", d.Message);
        Check.Equal(3, d.Related.Count, "every call is listed");
    }

    [Test]
    private static async Task A_missing_brace_of_an_inner_loop_is_placed_by_indentation(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Text = "fn total(n: Int) -> Int {\n    var sum = 0\n    var i = 0\n    while i < n {\n        sum += i\n        i += 1\n\n    return sum\n}\n\nfn main() {\n    print(\"{total(3)}\")\n}\n";
        CheckedFile file = CheckText(Text);
        OneError(file);
        Diagnostic d = Only(file, DiagnosticCodes.MissingClosingBracket);
        Check.Equal(8, d.Location.Start.Line, "the fix goes before 'return sum'");
        Check.Equal(4, d.Related.Single().Location.Start.Line, "the loop's '{' is named, not the function's");
        Check.Contains("the block opened on line 4 is never closed", d.Message);
        TextEdit edit = d.Fixes.Single().Edits.Single();
        Check.Equal("    }\n", edit.Replacement, "the '}' is indented like the loop");
        NoMachineSafeFix(file);
        int at = edit.Location.Span.Start;
        Accepted(CheckText(Text[..at] + edit.Replacement + Text[at..]));
    }

    [Test]
    private static async Task A_removed_parameter_still_used_in_the_body_is_folded_into_the_declaration_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn add(a: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.WrongArgumentCount);
        Check.Equal("(a: Int)", Underlined(d));
        Check.Contains("all 2 calls give 2 arguments, and its body still uses 'b', which is not a parameter", d.Message);
        Check.Contains("add it back to the parameter list", d.Message);
        Check.True(d.Related.Any(static r => r.Label == "'b' is used here"), "the use in the body is listed");
    }

    [Test]
    private static async Task A_parameter_removed_from_a_function_is_one_error_at_the_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn add(a: Int) -> Int {\n    return a + 1\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.WrongArgumentCount);
        Check.Equal("(a: Int)", Underlined(d));
        Check.Contains("all 2 calls give 2 arguments", d.Message);
    }

    [Test]
    private static async Task Calls_that_disagree_keep_one_error_per_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1)}\")\n    print(\"{add(1, 2, 3)}\")\n}\n");
        Check.Equal("AGNI2009,AGNI2009", Codes(file), "the calls disagree, so each call is reported");
        Check.True(file.AllDiagnostics.All(d => Underlined(d).StartsWith('(') && !Underlined(d).Contains(':', StringComparison.Ordinal)), "each error is at a call");
    }

    [Test]
    private static async Task One_call_with_the_right_count_keeps_the_error_at_the_wrong_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3)}\")\n    print(\"{add(4)}\")\n}\n");
        Check.Equal("AGNI2009,AGNI2009", Codes(file), "one call agrees with the declaration, so the calls are wrong");
        Check.True(file.AllDiagnostics.All(d => Underlined(d) is "(3)" or "(4)"), "each error is at a wrong call");
    }

    [Test]
    private static async Task A_generic_call_with_too_few_arguments_is_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn pick<T>(values: List<T>, fallback: T) -> T {\n    return fallback\n}\n\nfn main() {\n    print(\"{pick([1, 2], 0)}\")\n    print(\"{pick([1, 2])}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.WrongArgumentCount);
        Check.Equal("([1, 2])", Underlined(d), "no follow-on type error against the unfilled T (D-193)");
    }

    [Test]
    private static async Task A_function_passed_as_a_value_keeps_the_error_at_the_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn add(a: Int) -> Int {\n    return a + 1\n}\n\nfn main() {\n    let f = add\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n    print(\"{f(1)}\")\n}\n");
        Check.Equal("AGNI2009,AGNI2009", Codes(file), "the function is also used as a value, so the calls are reported");
        Check.SameItems(["(1, 2)", "(3, 4)"], file.AllDiagnostics.Select(Underlined), "the calls are underlined");
    }

    [Test]
    private static async Task Swapped_arguments_of_different_types_are_one_error_with_a_safe_swap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn label(name: Text, count: Int) -> Text {\n    return \"{name} {count}\"\n}\n\nfn main() {\n    print(label(3, \"tea\"))\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.TypeMismatch);
        Check.Equal("3, \"tea\"", Underlined(d), "both arguments are underlined");
        Check.Contains("swapped", d.Message);
        string fixedText = ApplySafeFixes(file);
        Check.Contains("label(\"tea\", 3)", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task Swapped_arguments_that_are_not_next_to_each_other_are_found(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn line(name: Text, count: Int, done: Bool) -> Text {\n    return \"{name} {count} {done}\"\n}\n\nfn main() {\n    print(line(true, 3, \"tea\"))\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.TypeMismatch);
        Check.Contains("'name' (Text) and 'done' (Bool)", d.Message);
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task Swapping_arguments_that_need_evaluation_is_only_suggested(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string declarations = "fn five() -> Int {\n    return 5\n}\n\nfn label(name: Text, count: Int) -> Text {\n    return \"{name} {count}\"\n}\n\n";
        (string Setup, string Value)[] cases = [("", "five()"), ("    let xs = [5]\n", "xs[0]")];
        foreach ((string setup, string value) in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile file = CheckText(declarations + $"fn main() {{\n{setup}    print(label({value}, \"tea\"))\n}}\n");
            Diagnostic d = Only(file, DiagnosticCodes.TypeMismatch);
            Check.Equal(value, d.Fixes.Single().Edits[1].Replacement);
            NoMachineSafeFix(file);
        }
    }

    [Test]
    private static async Task Swapped_labelled_values_keep_their_labels(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Area.Replace("height: Int", "height: Text", StringComparison.Ordinal).Replace("width * height", "width", StringComparison.Ordinal) + "fn main() {\n    print(\"{area(width: \"x\", height: 4)}\")\n}\n");
        Only(file, DiagnosticCodes.TypeMismatch);
        Check.Contains("area(width: 4, height: \"x\")", ApplySafeFixes(file));
    }

    [Test]
    private static async Task Two_wrong_arguments_that_do_not_swap_keep_two_errors(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Area + "fn main() {\n    print(\"{area(true, \"x\")}\")\n}\n");
        Check.Equal("AGNI2005,AGNI2005", Codes(file));
    }

    [Test]
    private static async Task A_let_changed_in_several_places_is_one_error_at_the_first_change(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let n = 10\n    n += 2\n    n -= 1\n    n = 3\n    print(\"{n}\")");
        Diagnostic d = Only(file, DiagnosticCodes.CannotChange);
        Check.Equal(3, d.Location.Start.Line, "the first change is underlined");
        Check.Contains("2 more places (lines 4, 5)", d.Message);
        Check.Equal(2, d.Related.Count(r => r.Label == "also changed here"), "the other changes are listed");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("var n = 10", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_let_changed_once_keeps_the_plain_message(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let n = 10\n    n += 2\n    print(\"{n}\")", DiagnosticCodes.CannotChange);
        Check.Equal("'n' is declared with 'let', so it cannot be changed. Declare it with 'var' if it must change.", d.Message);
    }

    [Test]
    private static async Task A_misspelled_declaration_with_one_use_is_reported_at_the_use(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn greeeting() -> Text {\n    return \"hi\"\n}\n\nfn main() {\n    print(greeting())\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.UnknownName);
        Check.Equal("greeting", Underlined(d), "with one use it is 50/50 which side is wrong, so the use is underlined (D-296)");
        Check.Contains("Did you mean 'greeeting'?", d.Message);
    }

    [Test]
    private static async Task A_misspelled_value_with_one_use_is_reported_at_the_use(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let totl = 3\n    print(\"{total}\")", DiagnosticCodes.UnknownName);
        Check.Equal("total", Underlined(d), "the use is underlined (D-296)");
        Check.Contains("Did you mean 'totl'?", d.Message);
    }
}
