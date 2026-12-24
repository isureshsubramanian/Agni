using Agni.Core;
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

    private static Task Repeated_type_arguments_share_the_same_lowered_type(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parameter", static _ =>
                {
                    const string source = """
                        record Pair<A, B> {
                            a: A
                            b: B
                        }

                        fn take(p: Pair<Pair<Int, Int>, Pair<Int, Int>>) {}
                        """;
                    CheckedFile file = CheckText(source);
                    Accepted(file);
                    CoreType type = CoreLowering.Lower(file).Functions.Single(f => f.Name == "take").Parameters[0].Type;
                    Check.True(ReferenceEquals(type.Arguments[0], type.Arguments[1]), "repeated types should be lowered once");
                    return Task.CompletedTask;
                }),
            ], cancellationToken);

    [Test(Smoke = true)]
    private static async Task Matches_report_missing_and_unreachable_arms(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("missing choice arm",
                Shapes + "fn area(shape: Shape) -> Float {\n    return match shape {\n        Circle(r) => r\n        Dot => 0.0\n    }\n}\n",
                static source =>
                {
                    Diagnostic missing = RejectedWith(source, DiagnosticCodes.MissingCase);
                    Check.Equal("This 'match' does not handle the case Square(_). Add an arm for it, or an 'else =>' arm.", missing.Message, "message");
                    Check.Equal("match", Underlined(missing), "underlined");
                    Check.Equal(1, missing.Fixes.Count, "one fix");
                    Check.True(!missing.Fixes[0].IsMachineSafe, "adding an arm needs a person to fill it in");
                }),
            ("missing nested cases",
                "choice Problem {\n    NotFound\n    TooBig(limit: Int)\n}\n\nchoice Answer {\n    Found(cents: Int)\n    Failed(problem: Problem)\n}\n\n"
                + "fn f(a: Answer) -> Int {\n    return match a {\n        Failed(TooBig(_)) => 1\n    }\n}\n",
                static source =>
                {
                    Diagnostic missing = RejectedWith(source, DiagnosticCodes.MissingCase);
                    Check.Equal("This 'match' does not handle the cases Found(_) and Failed(NotFound). Add an arm for each, or an 'else =>' arm.", missing.Message, "message");
                }),
            ("missing fallback arm",
                "    let n = 2\n    match n {\n        1 => print(\"one\")\n        2 => print(\"two\")\n    }",
                static source =>
                {
                    Diagnostic missing = BodyRejectedWith(source, DiagnosticCodes.MissingCase);
                    Check.True(missing.Message.Contains("'else =>'", StringComparison.Ordinal), missing.Message);
                    Accepted(CheckBody("    let flag = true\n    match flag {\n        true => print(\"y\")\n        false => print(\"n\")\n    }"));
                }),
            ("out of range Byte patterns",
                "fn f(n: Byte) -> Int {\n    return match n {\n        -1 => 0\n        256 => 1\n        else => 2\n    }\n}\n",
                static source =>
                {
                    Check.Equal(2, CheckText(source).Diagnostics.Count(static d => d.Code == DiagnosticCodes.NumberDoesNotFitByte.Code));
                }),
            ("Byte range pattern breaks its rule",
                "type Small = Byte where value >= 1 and value <= 9\n\nfn f(s: Small) -> Int {\n    return match s {\n        0 => 1\n        else => 2\n    }\n}\n",
                static source =>
                {
                    Diagnostic wrong = RejectedWith(source, DiagnosticCodes.WrittenValueBreaksRule);
                    Check.Equal("0", Underlined(wrong), "the pattern is outside Small");
                }),
            ("unreachable arms",
                Shapes + "fn f(s: Shape) {\n    match s {\n        Circle(_) => print(\"a\")\n        else => print(\"b\")\n        Dot => print(\"c\")\n    }\n}\n",
                static source =>
                {
                    Diagnostic never = RejectedWith(source, DiagnosticCodes.ArmNeverRuns);
                    Check.Equal("Dot", Underlined(never), "underlined");
                    RejectedWith(Shapes + "fn f(s: Shape) {\n    match s {\n        Circle(_) => print(\"a\")\n        Square(_) => print(\"b\")\n        Dot => print(\"c\")\n        else => print(\"d\")\n    }\n}\n", DiagnosticCodes.ArmNeverRuns);
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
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
    private static Task Constructor_field_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("safe label fixes", Constructor_label_diagnostics_offer_safe_fixes),
                ("out of order or missing", Fields_out_of_order_or_missing_are_reported_once),
            ], cancellationToken);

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
    private static Task Choice_patterns_and_field_access_are_validated(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("pattern case names, fields and bindings", Choice_patterns_validate_case_names_fields_and_bindings),
                ("fields through match", Fields_of_a_choice_are_read_through_match),
            ], cancellationToken);

    private static async Task Choice_patterns_validate_case_names_fields_and_bindings(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("pattern field count",
                Shapes + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle => 1.0\n        Square(a, b) => a\n        Dot => 0.0\n    }\n}\n",
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.Equal("AGNI2106,AGNI2106", Codes(file), "codes");
                    Check.True(ApplySafeFixes(file).Contains("Circle(_) => 1.0", StringComparison.Ordinal), "fix adds the wildcard");
                }),
            ("unknown case spelling",
                Shapes + "fn f(s: Shape) {\n    match s {\n        Circel(_) => print(\"a\")\n        else => print(\"b\")\n    }\n}\n",
                static source =>
                {
                    Diagnostic unknown = RejectedWith(source, DiagnosticCodes.UnknownCase);
                    Check.True(unknown.Message.Contains("Did you mean 'Circle'?", StringComparison.Ordinal), unknown.Message);
                }),
            ("different arm result types",
                Shapes + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle(r) => r\n        Square(_) => \"square\"\n        Dot => 0.0\n    }\n}\n",
                static source =>
                {
                    RejectedWith(source, DiagnosticCodes.TypeMismatch);
                }),
            ("pattern name conflict",
                Shapes + "fn f(s: Shape, r: Float) -> Float {\n    return match s {\n        Circle(r) => r\n        else => 0.0\n    }\n}\n",
                static source =>
                {
                    RejectedWith(source, DiagnosticCodes.NameAlreadyUsed);
                }),
            ("pattern binding named like a function",
                Shapes + "fn room() -> Float {\n    return 2.0\n}\n\nfn f(s: Shape) -> Float {\n    return match s {\n        Circle(room) => room\n        else => 0.0\n    }\n}\n",
                static source =>
                {
                    Diagnostic clash = RejectedWith(source, DiagnosticCodes.NameAlreadyUsed);
                    Check.Contains("'room' is already the name of a function in this file, so a match binding cannot use it", clash.Message);
                    Check.Contains("Give the binding a different name, such as 'r'.", clash.Message);
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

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
    private static async Task Record_and_case_names_start_with_a_capital(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("record line {\n    name: Text\n}\n", DiagnosticCodes.NameStyle);
    }

    [Test]
    private static async Task Generic_records_and_record_functions_are_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("record Box<T> {\n    item: T\n}\n"));
        Accepted(CheckText("record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n}\n"));
        await Repeated_type_arguments_share_the_same_lowered_type(cancellationToken).ConfigureAwait(false);
    }
}
