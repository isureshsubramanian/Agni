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
    private static async Task Broken_data_and_match_declarations_do_not_cascade(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, bool IsBody, DiagnosticCodeInfo Error)[] rows =
        [
            ("field without a type", "record Point {\n    x: Int\n    y:\n}\n\nfn main() {\n    let p = Point(x: 1, y: 2)\n    print(\"{p.x} {p.z}\")\n}\n", false, DiagnosticCodes.ExpectedType),
            ("case with unclosed brackets", "choice Shape {\n    Circle(radius: Float\n    Square(side: Float)\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n        Square(x) => return x\n    }\n}\n" + Main, false, DiagnosticCodes.MissingToken),
            ("line that is not a case", "choice Shape {\n    Circle(radius: Float)\n    42\n}\n\nfn area(s: Shape) -> Float {\n    match s {\n        Circle(r) => return r\n    }\n}\n" + Main, false, DiagnosticCodes.ExpectedCase),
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
    private static async Task Syntax_recovery_reports_the_right_errors_and_fixes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("unfinished match arm",
                Shapes + "fn area(s: Shape) -> Float {\n    let a = match s {\n        Circle(r) => 3.0 * r +\n        Square(x) => x * x\n    }\n    let b: Int = \"no\"\n    return a\n}\n" + Main,
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.Equal("AGNI1110,AGNI2005", Codes(file), "the broken arm and the separate mistake on a later line");
                }),
            ("reserved field names",
                "record Point {\n    value: Int\n    await: Int\n    y: Int\n}\n\nfn main() {\n    print(\"a\")\n}\n",
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.Equal("AGNI1102,AGNI1102", Codes(file), "one error for each reserved word used as a field name");
                    Check.True(file.AllDiagnostics.All(d => d.Message.Contains("cannot name a field", StringComparison.Ordinal)), Codes(file));
                }),
            ("reserved record name",
                "record await {\n    x: Int\n}\n\nfn main() {\n    print(\"a\")\n}\n",
                static source =>
                {
                    Diagnostic d = OnlyError(CheckText(source), DiagnosticCodes.MissingToken);
                    Check.True(d.Message.Contains("reserved word", StringComparison.Ordinal), d.Message);
                }),
            ("doubled case comma",
                "choice Light {\n    Red,,\n    Green\n}\n\nfn main() {\n    print(\"{Red}\")\n}\n",
                static source =>
                {
                    Diagnostic d = OnlyError(CheckText(source), DiagnosticCodes.UnexpectedToken);
                    Check.True(d.Fixes.Count == 1 && d.Fixes[0].IsMachineSafe, "the fix deletes the comma");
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

    private static Diagnostic OnlyError(CheckedFile file, DiagnosticCodeInfo code, string? label = null)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(
            errors.Length == 1 && errors[0].Code == code.Code,
            $"{(label is null ? string.Empty : label + ": ")}expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }
}
