using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Records;

internal static class RecordsCascadeTests
{
    private const string Shapes = "choice Shape {\n    Circle(radius: Float)\n    Square(side: Float)\n}\n\n";

    private const string Main = "\nfn main() {\n    print(\"{area(Circle(radius: 1.0))}\")\n}\n";

    [Test(Smoke = true)]
    private static async Task Broken_data_declarations_do_not_cascade(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, DiagnosticCodeInfo Error)[] rows =
        [
            ("field without a type", "record Point {\n    x: Int\n    y:\n}\n\nfn main() {\n    let p = Point(x: 1, y: 2)\n    print(\"{p.x} {p.z}\")\n}\n", DiagnosticCodes.ExpectedType),
            ("case with unclosed brackets", "choice Shape {\n    Circle(radius: Float\n    Square(side: Float)\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n        Square(x) => return x\n    }\n}\n" + Main, DiagnosticCodes.MissingToken),
            ("line that is not a case", "choice Shape {\n    Circle(radius: Float)\n    42\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n    }\n}\n" + Main, DiagnosticCodes.ExpectedCase),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OnlyError(CheckText(row.Source), row.Error, row.Label);
        }
    }

    [Test(Smoke = true)]
    private static async Task Broken_match_arms_do_not_cascade(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, bool IsBody, DiagnosticCodeInfo Error)[] rows =
        [
            ("missing pattern", Shapes + "fn area(s: Shape) -> Float {\n    return match s {\n        => 1.0\n        Square(x) => x * x\n    }\n}\n" + Main, false, DiagnosticCodes.ExpectedPattern),
            ("missing arrow", Shapes + "fn area(s: Shape) -> Float {\n    return match s {\n        Circle(r) 3.0 * r\n        Square(x) => x * x\n    }\n}\n" + Main, false, DiagnosticCodes.MissingToken),
            ("unfinished value", "let x = 3\nlet n = match x {\n    0 => \"zero\"\n    _ => \"many\" +\n}\nprint(n)", true, DiagnosticCodes.ExpectedExpression),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OnlyError(row.IsBody ? CheckBody(row.Source) : CheckText(row.Source), row.Error, row.Label);
        }
    }

    [Test]
    private static async Task An_arm_that_runs_on_into_the_next_gives_one_error_and_later_lines_are_still_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Shapes + "fn area(s: Shape) -> Float {\n    let a = match s {\n        Circle(r) => 3.0 * r +\n        Square(x) => x * x\n    }\n    let b: Int = \"no\"\n    return a\n}\n" + Main);
        Check.Equal("AGNI1110,AGNI2005", Codes(file), "the broken arm and the separate mistake on a later line");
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

    private static Diagnostic OnlyError(CheckedFile file, DiagnosticCodeInfo code, string? label = null)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(
            errors.Length == 1 && errors[0].Code == code.Code,
            $"{(label is null ? string.Empty : label + ": ")}expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }
}
