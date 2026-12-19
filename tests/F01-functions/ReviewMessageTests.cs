using System.Text;
using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class ReviewMessageTests
{
    [Test(FullGate = true)]
    private static Task Names_and_return_diagnostic_messages(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("Int return from a valueless function", A_return_of_an_Int_in_a_function_that_gives_nothing_says_an_Int),
                ("parameter named underscore is one clear error", A_parameter_named_underscore_is_one_clear_error),
                ("let result and let value say the names are built in", Let_result_and_let_value_say_the_names_are_built_in),
            ],
            cancellationToken);

    private static async Task A_return_of_an_Int_in_a_function_that_gives_nothing_says_an_Int(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f() {\n    return 1\n}\nfn main() {\n    f()\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("gives an Int.", d.Message);
        Check.DoesNotContain("a Int", d.Message);
    }

    private static async Task A_parameter_named_underscore_is_one_clear_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith("fn f(_: Int) {\n    print(\"x\")\n}\nfn main() {\n    f(1)\n}\n", DiagnosticCodes.MissingToken);
        Check.Contains("'_' cannot name a parameter", d.Message);
    }

    private static async Task Let_result_and_let_value_say_the_names_are_built_in(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string name in new[] { "result", "value" })
        {
            Diagnostic d = BodyRejectedWith($"    let {name} = 1", DiagnosticCodes.MissingToken);
            Check.Contains($"'{name}' is one of Agni's built-in names", d.Message);
        }

        Diagnostic reserved = BodyRejectedWith("    var type = 1", DiagnosticCodes.MissingToken);
        Check.Contains("'type' is a reserved word", reserved.Message);
    }

    [Test(FullGate = true)]
    private static Task Literal_diagnostic_messages(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("surrogate half escape says why it is not a character", A_surrogate_half_escape_says_why_it_is_not_a_character),
                ("prefixed number that is too big has a plain message", A_prefixed_number_that_is_too_big_has_a_plain_message),
                ("smallest int with a method call points to brackets", The_smallest_Int_with_a_method_call_points_to_brackets),
                ("two values inside a text insert", Two_values_in_one_text_insert_offer_two_fixes_neither_machine_safe),
            ],
            cancellationToken);

    private static async Task A_surrogate_half_escape_says_why_it_is_not_a_character(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    print(\"\\u{D800}\")", DiagnosticCodes.BadCharacterEscape);
        Check.Contains("surrogate halves", d.Message);
        Check.DoesNotContain("one to six hexadecimal digits", d.Message);
    }

    private static async Task A_prefixed_number_that_is_too_big_has_a_plain_message(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let h = 0x8000_0000_0000_0000\n    print(\"{h}\")", DiagnosticCodes.WholeNumberTooBig);
        Check.DoesNotContain("-9223372036854775808", d.Message);
        Check.Contains("the largest Int is 9223372036854775807.", d.Message);
    }

    private static async Task The_smallest_Int_with_a_method_call_points_to_brackets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let a = -9223372036854775808.to_float()\n    print(\"{a}\")", DiagnosticCodes.WholeNumberTooBig);
        Check.Contains("(-9223372036854775808)", d.Message);
        Accepted(CheckBody("    let a = (-9223372036854775808).to_float()\n    let b = -9223372036854775808\n    print(\"{a} {b}\")"));
    }

    [Test(FullGate = true)]
    private static Task Unsupported_operator_diagnostic_messages(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plus plus and minus minus name the replacement", Plus_plus_and_minus_minus_name_the_replacement),
                ("double ampersand and double bar name and and or", Double_ampersand_and_double_bar_name_and_and_or),
            ],
            cancellationToken);

    private static async Task Plus_plus_and_minus_minus_name_the_replacement(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic plus = BodyRejectedWith("    var c = 0\n    c++\n    print(\"{c}\")", DiagnosticCodes.ExpectedExpression);
        Check.Contains("'c += 1'", plus.Message);
        Diagnostic minus = BodyRejectedWith("    var c = 0\n    c--\n    print(\"{c}\")", DiagnosticCodes.ExpectedExpression);
        Check.Contains("'c -= 1'", minus.Message);
    }

    private static async Task Double_ampersand_and_double_bar_name_and_and_or(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic and = BodyRejectedWith("    let b = true && false\n    print(\"{b}\")", DiagnosticCodes.ExpectedExpression);
        Check.Contains("Agni writes 'and', not '&&'", and.Message);
        Check.Equal(1, and.Fixes.Count, "one suggested fix");
        Diagnostic or = BodyRejectedWith("    let b = true || false\n    print(\"{b}\")", DiagnosticCodes.ExpectedExpression);
        Check.Contains("Agni writes 'or', not '||'", or.Message);
    }

    private static async Task Two_values_in_one_text_insert_offer_two_fixes_neither_machine_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    print(\"the set is {4, 1000}\")", DiagnosticCodes.UnexpectedToken);
        Check.Contains("Only one value may be inserted", d.Message);
        Check.Equal(2, d.Fixes.Count, "delete and escape");
        Check.True(d.Fixes.All(f => !f.IsMachineSafe), "deleting ', 1000' would silently print 4, so no fix is machine-safe");
        Check.Contains("Delete", d.Fixes[0].Title);
        Check.Equal("Write \\{ and \\} to show braces", d.Fixes[1].Title, "second fix");
        string escaped = Apply(d.Location.File.Text, d.Fixes[1]);
        Check.Equal("fn main() {\n    print(\"the set is \\{4, 1000\\}\")\n}\n", escaped, "text after the escape fix");
        Accepted(CheckText(escaped));
    }

    [Test(FullGate = true)]
    private static async Task D206_long_operator_chains_prefix_runs_and_else_if_chains_do_not_count_toward_the_nesting_limit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("    let x = " + string.Join(" + ", Enumerable.Repeat("1", 200)) + "\n    print(\"{x}\")"));
        Accepted(CheckBody("    let x = " + string.Concat(Enumerable.Repeat("not ", 200)) + "true\n    print(\"{x}\")"));
        var chain = new StringBuilder("    let x = 5\n    if x == 0 {\n        print(\"0\")\n    }");
        for (int i = 1; i < 200; i++)
        {
            chain.Append(" else if x == ").Append(i).Append(" {\n        print(\"").Append(i).Append("\")\n    }");
        }

        Accepted(CheckBody(chain.ToString()));
        Check.Equal("AGNI1109", Codes(CheckBody("    let x = " + new string('(', 150) + "1" + new string(')', 150) + "\n    print(\"{x}\")")));
        Check.Equal("AGNI1109", Codes(CheckBody("    let x = " + string.Concat(Enumerable.Repeat("-(", 300)) + "1" + new string(')', 300) + "\n    print(\"{x}\")")));
    }

    private static string Apply(string text, SuggestedFix fix)
    {
        var result = new StringBuilder(text);
        foreach (TextEdit edit in fix.Edits.OrderByDescending(e => e.Location.Span.Start))
        {
            result.Remove(edit.Location.Span.Start, edit.Location.Span.Length).Insert(edit.Location.Span.Start, edit.Replacement);
        }

        return result.ToString();
    }
}
