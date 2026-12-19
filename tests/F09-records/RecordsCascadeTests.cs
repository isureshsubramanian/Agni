using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Records;

internal static class RecordsCascadeTests
{
    private const string Shapes = "choice Shape {\n    Circle(radius: Float)\n    Square(side: Float)\n}\n\n";

    private const string Main = "\nfn main() {\n    print(\"{area(Circle(radius: 1.0))}\")\n}\n";

    [Test]
    private static async Task A_field_without_a_type_gives_one_error_and_its_record_is_still_known(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText("record Point {\n    x: Int\n    y:\n}\n\nfn main() {\n    let p = Point(x: 1, y: 2)\n    print(\"{p.x} {p.z}\")\n}\n"),
            DiagnosticCodes.ExpectedType);
    }

    [Test]
    private static async Task A_case_whose_brackets_are_left_open_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText("choice Shape {\n    Circle(radius: Float\n    Square(side: Float)\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n        Square(x) => return x\n    }\n}\n" + Main),
            DiagnosticCodes.MissingToken);
    }

    [Test]
    private static async Task A_line_in_a_choice_that_is_not_a_case_hides_the_missing_case_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText("choice Shape {\n    Circle(radius: Float)\n    42\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n    }\n}\n" + Main),
            DiagnosticCodes.ExpectedCase);
    }

    [Test]
    private static async Task A_missing_pattern_gives_one_error_and_no_missing_case(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText(Shapes + "fn area(s: Shape) -> Float {\n    return match s {\n        => 1.0\n        Square(x) => x * x\n    }\n}\n" + Main),
            DiagnosticCodes.ExpectedPattern);
    }

    [Test]
    private static async Task A_missing_arrow_in_an_arm_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(
            CheckText(Shapes + "fn area(s: Shape) -> Float {\n    return match s {\n        Circle(r) 3.0 * r\n        Square(x) => x * x\n    }\n}\n" + Main),
            DiagnosticCodes.MissingToken);
    }

    [Test]
    private static async Task An_arm_that_runs_on_into_the_next_gives_one_error_and_later_lines_are_still_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Shapes + "fn area(s: Shape) -> Float {\n    let a = match s {\n        Circle(r) => 3.0 * r +\n        Square(x) => x * x\n    }\n    let b: Int = \"no\"\n    return a\n}\n" + Main);
        Check.Equal("AGNI1110,AGNI2005", Codes(file), "the broken arm and the separate mistake on a later line");
    }

    [Test]
    private static async Task A_value_left_open_in_an_arm_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError(CheckBody("let x = 3\nlet n = match x {\n    0 => \"zero\"\n    _ => \"many\" +\n}\nprint(n)"), DiagnosticCodes.ExpectedExpression);
    }

    [Test]
    private static async Task Each_broken_field_line_gets_its_own_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Point {\n    value: Int\n    await: Int\n    y: Int\n}\n\nfn main() {\n    print(\"a\")\n}\n");
        Check.Equal("AGNI1102,AGNI1102", Codes(file), "one error for each reserved word used as a field name");
        Check.True(file.AllDiagnostics.All(d => d.Message.Contains("cannot name a field", StringComparison.Ordinal)), Codes(file));
    }

    [Test]
    private static async Task A_reserved_word_as_a_record_name_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = OnlyError(CheckText("record await {\n    x: Int\n}\n\nfn main() {\n    print(\"a\")\n}\n"), DiagnosticCodes.MissingToken);
        Check.True(d.Message.Contains("reserved word", StringComparison.Ordinal), d.Message);
    }

    [Test]
    private static async Task A_doubled_comma_in_a_choice_gives_one_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = OnlyError(CheckText("choice Light {\n    Red,,\n    Green\n}\n\nfn main() {\n    print(\"{Red}\")\n}\n"), DiagnosticCodes.UnexpectedToken);
        Check.True(d.Fixes.Count == 1 && d.Fixes[0].IsMachineSafe, "the fix deletes the comma");
    }

    private static Diagnostic OnlyError(CheckedFile file, DiagnosticCodeInfo code)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(
            errors.Length == 1 && errors[0].Code == code.Code,
            $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }
}
