using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class OneMistakeTests
{
    private const string Area = "fn area(width: Int, height: Int) -> Int {\n    return width * height\n}\n\n";

    private static void OneError(CheckedFile file) =>
        Check.True(file.AllDiagnostics.Count() == 1, "one mistake gives one error (D-193), but got:\n" + DiagnosticText.Format(file.AllDiagnostics));

    private static void NoMachineSafeFix(CheckedFile file) =>
        Check.True(file.AllDiagnostics.All(d => d.Fixes.All(f => !f.IsMachineSafe)), "only a suggested fix:\n" + DiagnosticText.Format(file.AllDiagnostics));

    [Test(Smoke = true)]
    private static async Task Unused_call_results_suggest_how_to_use_or_ignore_them(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string[] Replacements, string[] MessageParts)[] cases =
        [
            ("ignore only",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    double(4)\n}\n",
                ["let _ = "],
                []),
            ("return or ignore",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\n\nfn twice(n: Int) -> Int {\n    double(n)\n    return n + n\n}\n\nfn main() {\n    print(\"{twice(2)}\")\n}\n",
                ["return ", "let _ = "],
                ["'return'", "'let _ = '"]),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CheckedFile file = CheckText(row.Source);
                Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
                foreach (string part in row.MessageParts)
                {
                    Check.Contains(part, d.Message);
                }

                if (row.Replacements.Length == 1)
                {
                    Check.Equal(1, d.Fixes.Count, "one fix is offered");
                    Check.Equal(1, d.Fixes[0].Edits.Count, "the fix has one edit");
                    Check.Equal(row.Replacements[0], d.Fixes[0].Edits[0].Replacement, "'let _ = ' is offered");
                }
                else
                {
                    Check.True(d.Fixes.All(f => f.Edits.Count == 1), "each fix has one edit");
                    Check.SameItems(row.Replacements, d.Fixes.Select(f => f.Edits.Single().Replacement), "both are offered (D-294)");
                }

                NoMachineSafeFix(file);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Call_argument_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("argument count diagnostics", Argument_count_diagnostics),
                ("swapped argument diagnostics", Swapped_argument_diagnostics),
            ],
            cancellationToken);

    private static Task Argument_count_diagnostics(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Agreement at declaration", Agreeing_calls_report_the_argument_count_at_the_declaration),
                ("Uncertain declaration", Wrong_argument_counts_are_reported_at_the_calls_when_the_declaration_is_uncertain),
                ("Generic call", A_generic_call_with_too_few_arguments_is_one_error),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Agreeing_calls_report_the_argument_count_at_the_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Parameters, string Message, int? RelatedCount, string? BodyUse)[] cases =
        [
            ("added parameter",
                "fn double(n: Int, extra: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{double(1)}\")\n    print(\"{double(2)}\")\n    print(\"{double(3)}\")\n}\n",
                "(n: Int, extra: Int)",
                "all 3 calls give 1 argument",
                3,
                null),
            ("removed parameter still used",
                "fn add(a: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n}\n",
                "(a: Int)",
                "all 2 calls give 2 arguments, and its body still uses 'b', which is not a parameter",
                null,
                "'b' is used here"),
            ("removed parameter",
                "fn add(a: Int) -> Int {\n    return a + 1\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n}\n",
                "(a: Int)",
                "all 2 calls give 2 arguments",
                null,
                null),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic d = Only(CheckText(row.Source), DiagnosticCodes.WrongArgumentCount);
                Check.Equal(row.Parameters, Underlined(d), "the parameter list is underlined");
                Check.Contains(row.Message, d.Message);
                if (row.RelatedCount is int count)
                {
                    Check.Equal(count, d.Related.Count, "every call is listed");
                }

                if (row.BodyUse is string label)
                {
                    Check.Contains("add it back to the parameter list", d.Message);
                    Check.True(d.Related.Any(r => r.Label == label), "the use in the body is listed");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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

    private static async Task Wrong_argument_counts_are_reported_at_the_calls_when_the_declaration_is_uncertain(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Func<IEnumerable<Diagnostic>, bool>? AtCalls, string[]? Underlines)[] cases =
        [
            ("disagreeing calls",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1)}\")\n    print(\"{add(1, 2, 3)}\")\n}\n",
                static diagnostics => diagnostics.All(d => Underlined(d).StartsWith('(') && !Underlined(d).Contains(':', StringComparison.Ordinal)),
                null),
            ("one correct call",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n    print(\"{add(3)}\")\n    print(\"{add(4)}\")\n}\n",
                static diagnostics => diagnostics.All(d => Underlined(d) is "(3)" or "(4)"),
                null),
            ("function used as a value",
                "fn add(a: Int) -> Int {\n    return a + 1\n}\n\nfn main() {\n    let f = add\n    print(\"{add(1, 2)}\")\n    print(\"{add(3, 4)}\")\n    print(\"{f(1)}\")\n}\n",
                null,
                ["(1, 2)", "(3, 4)"]),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CheckedFile file = CheckText(row.Source);
                Check.Equal("AGNI2009,AGNI2009", Codes(file));
                if (row.AtCalls is not null)
                {
                    Check.True(row.AtCalls(file.AllDiagnostics), "each error is at a call");
                }

                if (row.Underlines is not null)
                {
                    Check.SameItems(row.Underlines, file.AllDiagnostics.Select(Underlined), "the calls are underlined");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_generic_call_with_too_few_arguments_is_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn pick<T>(values: List<T>, fallback: T) -> T {\n    return fallback\n}\n\nfn main() {\n    print(\"{pick([1, 2], 0)}\")\n    print(\"{pick([1, 2])}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.WrongArgumentCount);
        Check.Equal("([1, 2])", Underlined(d), "no follow-on type error against the unfilled T (D-193)");
    }

    private static Task Swapped_argument_diagnostics(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Safe swap", Swapped_arguments_offer_safe_fixes_for_values),
                ("Evaluation order", Swapping_arguments_that_need_evaluation_is_only_suggested),
                ("Independent type errors", Two_wrong_arguments_that_do_not_swap_keep_two_errors),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Swapped_arguments_offer_safe_fixes_for_values(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string? Underline, string? MessagePart, string? FixedCall, bool Recheck)[] cases =
        [
            ("adjacent arguments",
                "fn label(name: Text, count: Int) -> Text {\n    return \"{name} {count}\"\n}\n\nfn main() {\n    print(label(3, \"tea\"))\n}\n",
                "3, \"tea\"",
                "swapped",
                "label(\"tea\", 3)",
                true),
            ("nonadjacent arguments",
                "fn line(name: Text, count: Int, done: Bool) -> Text {\n    return \"{name} {count} {done}\"\n}\n\nfn main() {\n    print(line(true, 3, \"tea\"))\n}\n",
                null,
                "'name' (Text) and 'done' (Bool)",
                null,
                true),
            ("labelled arguments",
                Area.Replace("height: Int", "height: Text", StringComparison.Ordinal).Replace("width * height", "width", StringComparison.Ordinal) + "fn main() {\n    print(\"{area(width: \"x\", height: 4)}\")\n}\n",
                null,
                null,
                "area(width: 4, height: \"x\")",
                false),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CheckedFile file = CheckText(row.Source);
                Diagnostic d = Only(file, DiagnosticCodes.TypeMismatch);
                if (row.Underline is string underline)
                {
                    Check.Equal(underline, Underlined(d), "both arguments are underlined");
                }

                if (row.MessagePart is string message)
                {
                    Check.Contains(message, d.Message);
                }

                string fixedText = ApplySafeFixes(file);
                if (row.FixedCall is string call)
                {
                    Check.Contains(call, fixedText);
                }

                if (row.Recheck)
                {
                    Accepted(CheckText(fixedText));
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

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

    private static async Task Two_wrong_arguments_that_do_not_swap_keep_two_errors(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Area + "fn main() {\n    print(\"{area(true, \"x\")}\")\n}\n");
        Check.Equal("AGNI2005,AGNI2005", Codes(file));
    }

    internal static Task Writes_to_immutable_bindings(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Repeated writes", A_let_changed_in_several_places_is_one_error_at_the_first_change),
                ("One write", A_let_changed_once_keeps_the_plain_message),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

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

    private static async Task A_let_changed_once_keeps_the_plain_message(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let n = 10\n    n += 2\n    print(\"{n}\")", DiagnosticCodes.CannotChange);
        Check.Equal("'n' is declared with 'let', so it cannot be changed. Declare it with 'var' if it must change.", d.Message);
    }

    internal static async Task A_misspelling_with_one_use_is_reported_at_the_use(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Underline, string Suggestion)[] cases =
        [
            ("function",
                "fn greeeting() -> Text {\n    return \"hi\"\n}\n\nfn main() {\n    print(greeting())\n}\n",
                "greeting",
                "Did you mean 'greeeting'?"),
            ("local value",
                "fn main() {\n    let totl = 3\n    print(\"{total}\")\n}\n",
                "total",
                "Did you mean 'totl'?"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic d = Only(CheckText(row.Source), DiagnosticCodes.UnknownName);
                Check.Equal(row.Underline, Underlined(d), "the use is underlined (D-296)");
                Check.Contains(row.Suggestion, d.Message);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

}
