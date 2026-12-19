using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Records;

internal static class RecordsCheckTests
{
    private const string Shapes = "choice Shape {\n    Circle(radius: Float)\n    Square(side: Float)\n    Dot\n}\n\n";

    private const string Line = "record Line {\n    name: Text\n    cents: Int\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Samples_check_without_errors(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "order", "shapes", "nested" })
        {
            Accepted(CheckText(await RecordsKit.SampleAsync(name, cancellationToken).ConfigureAwait(false)));
        }
    }

    [Test(Smoke = true)]
    private static async Task A_missing_case_is_named_with_a_fix_that_adds_its_arm(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = Shapes + "fn area(shape: Shape) -> Float {\n    return match shape {\n        Circle(r) => r\n        Dot => 0.0\n    }\n}\n";
        Diagnostic missing = RejectedWith(text, DiagnosticCodes.MissingCase);
        Check.Equal("This 'match' does not handle the case Square(_). Add an arm for it, or an 'else =>' arm.", missing.Message, "message");
        Check.Equal("match", Underlined(missing), "underlined");
        Check.Equal(1, missing.Fixes.Count, "one fix");
        Check.True(!missing.Fixes[0].IsMachineSafe, "adding an arm needs a person to fill it in");
    }

    [Test]
    private static async Task Several_missing_cases_and_nested_ones_are_all_named(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "choice Problem {\n    NotFound\n    TooBig(limit: Int)\n}\n\nchoice Answer {\n    Found(cents: Int)\n    Failed(problem: Problem)\n}\n\n"
            + "fn f(a: Answer) -> Int {\n    return match a {\n        Failed(TooBig(_)) => 1\n    }\n}\n";
        Diagnostic missing = RejectedWith(text, DiagnosticCodes.MissingCase);
        Check.Equal("This 'match' does not handle the cases Found(_) and Failed(NotFound). Add an arm for each, or an 'else =>' arm.", missing.Message, "message");
    }

    [Test]
    private static async Task A_match_on_numbers_or_text_needs_an_else_arm(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic missing = BodyRejectedWith("    let n = 2\n    match n {\n        1 => print(\"one\")\n        2 => print(\"two\")\n    }", DiagnosticCodes.MissingCase);
        Check.True(missing.Message.Contains("'else =>'", StringComparison.Ordinal), missing.Message);
        Accepted(CheckBody("    let flag = true\n    match flag {\n        true => print(\"y\")\n        false => print(\"n\")\n    }"));
    }

    [Test]
    private static async Task An_arm_hidden_by_earlier_arms_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic never = RejectedWith(Shapes + "fn f(s: Shape) {\n    match s {\n        Circle(_) => print(\"a\")\n        else => print(\"b\")\n        Dot => print(\"c\")\n    }\n}\n", DiagnosticCodes.ArmNeverRuns);
        Check.Equal("Dot", Underlined(never), "underlined");
        RejectedWith(Shapes + "fn f(s: Shape) {\n    match s {\n        Circle(_) => print(\"a\")\n        Square(_) => print(\"b\")\n        Dot => print(\"c\")\n        else => print(\"d\")\n    }\n}\n", DiagnosticCodes.ArmNeverRuns);
    }

    [Test(Smoke = true)]
    private static async Task An_unknown_field_is_named_with_a_did_you_mean_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Line + "fn main() {\n    let tea = Line(name: \"tea\", cents: 1)\n    print(\"{tea.cent}\")\n}\n");
        Diagnostic unknown = Only(file, DiagnosticCodes.UnknownField);
        Check.Equal("cent", Underlined(unknown), "underlined");
        Check.True(unknown.Message.Contains("Did you mean 'cents'?", StringComparison.Ordinal), unknown.Message);
        Check.True(ApplySafeFixes(file).Contains("{tea.cents}", StringComparison.Ordinal), "the fix spells the field");
    }

    [Test]
    private static async Task Constructor_label_diagnostics_offer_safe_fixes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Arguments, DiagnosticCodeInfo Code, string FixedCall)[] rows =
        [
            ("misspelled label", "nme: \"tea\", cents: 1", DiagnosticCodes.UnknownField, "Line(name: \"tea\", cents: 1)"),
            ("missing label", "\"tea\", cents: 1", DiagnosticCodes.FieldsNotGiven, "Line(name: \"tea\", cents: 1)"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile file = CheckText(Line + $"fn main() {{\n    let tea = Line({row.Arguments})\n    print(\"{{tea}}\")\n}}\n");
            try
            {
                Only(file, row.Code);
                Check.Contains(row.FixedCall, ApplySafeFixes(file));
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Fields_out_of_order_or_missing_are_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile swapped = CheckText(Line + "fn main() {\n    let tea = Line(cents: 1, name: \"tea\")\n    print(\"{tea}\")\n}\n");
        Diagnostic once = Only(swapped, DiagnosticCodes.FieldsNotGiven);
        Check.True(once.Message.Contains("Line(name: ..., cents: ...)", StringComparison.Ordinal), once.Message);
        Diagnostic missing = RejectedWith(Line + "fn main() {\n    let tea = Line(name: \"tea\")\n    print(\"{tea}\")\n}\n", DiagnosticCodes.FieldsNotGiven);
        Check.True(missing.Message.Contains("also needs 'cents'", StringComparison.Ordinal), missing.Message);
    }

    [Test(Smoke = true)]
    private static async Task Duplicate_and_reserved_data_names_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, DiagnosticCodeInfo Code, int? DuplicateLine)[] rows =
        [
            ("duplicate case", "choice Light {\n    Red\n    Green\n    Red\n}\n", DiagnosticCodes.TypeDeclaredTwice, 4),
            ("duplicate record field", "record Line {\n    name: Text\n    name: Int\n}\n", DiagnosticCodes.FieldDeclaredTwice, null),
            ("duplicate case field", "choice Shape {\n    Rect(width: Float, width: Float)\n}\n", DiagnosticCodes.FieldDeclaredTwice, null),
            ("record and case share a name", "record Dot {\n    x: Int\n}\n\nchoice Shape {\n    Dot\n    Circle(r: Float)\n}\n", DiagnosticCodes.TypeDeclaredTwice, null),
            ("built-in record name", "record Text {\n    x: Int\n}\n", DiagnosticCodes.TypeDeclaredTwice, null),
            ("built-in choice name", "choice Maybe {\n    Some(x: Int)\n    Empty\n}\n", DiagnosticCodes.TypeDeclaredTwice, null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic diagnostic = RejectedWith(row.Source, row.Code);
                if (row.DuplicateLine is int line)
                {
                    Check.Equal(line, diagnostic.Location.Start.Line, "the second one is underlined");
                    Check.Equal(1, diagnostic.Related.Count, "points at the first");
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task A_choice_needs_at_least_one_case(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("choice Empty {\n}\n", DiagnosticCodes.ChoiceWithoutCases);
    }

    [Test]
    private static async Task A_pattern_gives_one_pattern_per_field(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Shapes + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle => 1.0\n        Square(a, b) => a\n        Dot => 0.0\n    }\n}\n");
        Check.Equal("AGNI2106,AGNI2106", Codes(file), "codes");
        Check.True(ApplySafeFixes(file).Contains("Circle(_) => 1.0", StringComparison.Ordinal), "fix adds the wildcard");
    }

    [Test]
    private static async Task An_unknown_case_in_a_pattern_suggests_the_closest(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic unknown = RejectedWith(Shapes + "fn f(s: Shape) {\n    match s {\n        Circel(_) => print(\"a\")\n        else => print(\"b\")\n    }\n}\n", DiagnosticCodes.UnknownCase);
        Check.True(unknown.Message.Contains("Did you mean 'Circle'?", StringComparison.Ordinal), unknown.Message);
    }

    [Test]
    private static async Task Fields_of_a_choice_are_read_through_match(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic read = RejectedWith(Shapes + "fn f(s: Shape) -> Float {\n    return s.radius\n}\n", DiagnosticCodes.ChoiceFieldRead);
        Check.Equal("radius", Underlined(read), "underlined");
    }

    [Test]
    private static async Task Only_fields_of_var_variables_can_change(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(Line + "fn main() {\n    let tea = Line(name: \"tea\", cents: 1)\n    tea.cents = 2\n}\n", DiagnosticCodes.CannotChange);
        RejectedWith(Line + "fn main() {\n    var tea = Line(name: \"tea\", cents: 1)\n    tea.cents = \"two\"\n}\n", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Every_arm_of_a_match_value_gives_the_same_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(Shapes + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle(r) => r\n        Square(_) => \"square\"\n        Dot => 0.0\n    }\n}\n", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Cases_without_fields_are_written_without_brackets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Shapes + "fn main() {\n    let d = Dot()\n    print(\"{d}\")\n}\n");
        Only(file, DiagnosticCodes.FieldsNotGiven);
        Check.True(ApplySafeFixes(file).Contains("let d = Dot\n", StringComparison.Ordinal), "brackets removed");
        RejectedWith(Shapes + "fn main() {\n    let c = Circle\n    print(\"{c}\")\n}\n", DiagnosticCodes.FieldsNotGiven);
        RejectedWith(Shapes + "fn main() {\n    let c = Shape\n    print(\"{c}\")\n}\n", DiagnosticCodes.UnknownCase);
    }

    [Test]
    private static async Task A_pattern_name_cannot_hide_another_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(Shapes + "fn f(s: Shape, r: Float) -> Float {\n    return match s {\n        Circle(r) => r\n        else => 0.0\n    }\n}\n", DiagnosticCodes.NameAlreadyUsed);
    }

    [Test]
    private static async Task Record_and_case_names_start_with_a_capital(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("record line {\n    name: Text\n}\n", DiagnosticCodes.NameStyle);
    }

    [Test]
    private static async Task Unfinished_record_features_say_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("record Box<T> {\n    item: T\n}\n", DiagnosticCodes.NotYetSupported);
        Accepted(CheckText("record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n}\n"));
    }
}
