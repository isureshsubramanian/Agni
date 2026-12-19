using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CascadeTests
{
    [Test]
    private static Task Diagnostics_after_a_syntax_or_checker_error(CancellationToken cancellationToken)
    {
        (string Label, (string Source, bool IsBody, DiagnosticCodeInfo Code, string? Underlined)[] Errors)[] singleErrors =
        [
            (
                "A range chain in a for gives only the chain error",
                [
                    ("for i in 1..5..9 {\n    print(\"x\")\n}", true, DiagnosticCodes.RangesDoNotChain, ".."),
                ]),
            (
                "An insert left open gives only the insert error",
                [
                    ("let cents = 5\nlet message = \"total {cents\nprint(message)", true, DiagnosticCodes.TextInsertNotClosed, null),
                ]),
            (
                "A text left open inside an insert gives only the insert error",
                [
                    ("let y = \"{zz\"\nprint(y)", true, DiagnosticCodes.TextInsertNotClosed, null),
                ]),
            (
                "A broken foreign type name hides errors on calls to its bindings",
                [
                    (
                        "foreign \"System.{Math}\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    let m = Max(3, 9)\n    print(\"{m + \"a\"}\")\n}\n",
                        false,
                        DiagnosticCodes.ForeignNeedsTypeName,
                        null),
                ]),
            (
                "A syntax error hides type errors in the same statement",
                [
                    ("var total = 0\ntotal + 1 = 3 + \"a\"", true, DiagnosticCodes.CannotAssign, null),
                    ("let Total = 1 < 2 < 3\nlet v = Total + 1", true, DiagnosticCodes.ComparisonsDoNotChain, null),
                    ("let v = if 1 < 2 < 3 { 1 } else { 2 }\nlet w = v + \"a\"", true, DiagnosticCodes.ComparisonsDoNotChain, null),
                ]),
        ];
        FunctionRows.Run(
            singleErrors,
            static row => row.Label,
            static row =>
        {
            foreach ((string source, bool isBody, DiagnosticCodeInfo code, string? underlined) in row.Errors)
            {
                Diagnostic diagnostic = OnlyError(isBody ? CheckBody(source) : CheckText(source), code);
                if (underlined is not null)
                {
                    Check.Equal(underlined, Underlined(diagnostic));
                }
            }
        },
            cancellationToken);

        (string Label, string Source, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "A broken function header reports once",
                "fn f(a: Int -> Int {\n    return a + 1\n}\n",
                static file =>
                {
                    Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(file));
                }),
            (
                "A reserved name on a declaration gives one error however often it is used",
                "fn work(n: Int) -> Result<Nothing, Text> {\n    var result: Result<Nothing, Text> = Ok()\n    if n > 1 {\n        result = Err(\"big\")\n    }\n    return result\n}\n",
                static file =>
                {
                    Check.Equal("AGNI1102", ErrorCodes(file));
                }),
            (
                "Each promise line reports on its own",
                "fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= result\n    ensures old(old(n)) <= result\n{\n    return n\n}\n",
                static file =>
                {
                    Check.Equal(DiagnosticCodes.ResultOutsideEnsures.Code + "," + DiagnosticCodes.OldOutsideEnsures.Code, ErrorCodes(file));
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(CheckText(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "A line ending in a broken operator does not swallow the next line",
                static () =>
                {
                    OnlyError(CheckBody("var c = 1\nc++\nprint(\"x\")"), DiagnosticCodes.ExpectedExpression);
                    CheckedFile file = CheckBody("var c = 1\nlet a = true\nlet b = false\nc++\nif a && b {\n    print(\"x\")\n}");
                    Check.Equal(DiagnosticCodes.ExpectedExpression.Code + "," + DiagnosticCodes.ExpectedExpression.Code, ErrorCodes(file));
                }),
            (
                "A foreign block missing its close brace gives one error",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(CheckText("foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\n")));
                    Check.Equal(DiagnosticCodes.MissingClosingBracket.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
            (
                "A test name left open does not also break the fixed name rule",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.TextInsertNotClosed.Code, ErrorCodes(CheckText("test \"adds {\n    print(\"x\")\n}\n")));
                    Check.Equal(DiagnosticCodes.TextInsertNotClosed.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("test \"adds {\n    print(\"x\")\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
            (
                "A broken type is not also reported as not yet supported",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.MissingToken.Code, ErrorCodes(CheckText("fn f(a: List<Int) {\n}\n")));
                    Check.Equal(DiagnosticCodes.MissingToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f(a: List<Int) {\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
            (
                "A broken parameter list of main is not also checked for its shape",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, ErrorCodes(CheckText("fn main(a: Int {\n}\n")));
                    Check.Equal(DiagnosticCodes.MissingClosingBracket.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn main(a: Int {\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
            (
                "A broken generic list is not also reported as not yet supported",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.UnexpectedToken.Code, ErrorCodes(CheckText("fn f<T(a: Int) {\n}\n")));
                    Check.Equal(DiagnosticCodes.UnexpectedToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f<T(a: Int) {\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
            (
                "A broken let pattern is not also reported as not yet supported",
                static () =>
                {
                    Check.Equal(DiagnosticCodes.UnexpectedToken.Code, ErrorCodes(CheckText("fn f() {\n    let (a, b = 1\n}\n")));
                    Check.Equal(DiagnosticCodes.UnexpectedToken.Code+","+DiagnosticCodes.UnknownName.Code, ErrorCodes(CheckText("fn f() {\n    let (a, b = 1\n}\nfn later() {\n    print(nosuch)\n}\n")));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, (string Source, bool IsBody, DiagnosticCodeInfo Code, string? Underlined)[] Errors)[] singleErrors =
        [
            (
                "A comparison chain in an if gives only the chain error",
                [
                    (
                        "let a = 1\nlet b = 2\nlet c = 3\nif a < b < c {\n    print(\"yes\")\n}",
                        true,
                        DiagnosticCodes.ComparisonsDoNotChain,
                        "<"),
                ]),
            (
                "A text left open in a call gives only the text error",
                [
                    ("print(\"hello)", true, DiagnosticCodes.TextNotClosed, null),
                ]),
            (
                "A value left broken makes later uses quiet",
                [
                    ("let x = 1 +\nlet y = x * 2\nlet z: Text = y\nprint(z)", true, DiagnosticCodes.ExpectedExpression, null),
                    ("let x = (1 + 2\nlet y = x + \"a\"\nprint(\"{y}\")", true, DiagnosticCodes.MissingClosingBracket, null),
                    ("let x = zz\nlet y = x + 1\nlet z: Text = y\nprint(z)", true, DiagnosticCodes.UnknownName, null),
                ]),
        ];
        FunctionRows.Run(
            singleErrors,
            static row => row.Label,
            static row =>
        {
            foreach ((string source, bool isBody, DiagnosticCodeInfo code, string? underlined) in row.Errors)
            {
                Diagnostic diagnostic = OnlyError(isBody ? CheckBody(source) : CheckText(source), code);
                if (underlined is not null)
                {
                    Check.Equal(underlined, Underlined(diagnostic));
                }
            }
        },
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Two independent mistakes still give two errors",
                static () =>
                {
                    CheckedFile file = CheckBody("let a = 1 < 2 < 3\nprint(\"hello)\nlet b = totl\nif 1 < 2 < 3 {\n    print(qq)\n}");
                    Check.Equal(
                        string.Join(
                            ",",
                            DiagnosticCodes.TextNotClosed.Code,
                            DiagnosticCodes.ComparisonsDoNotChain.Code,
                            DiagnosticCodes.ComparisonsDoNotChain.Code,
                            DiagnosticCodes.UnknownName.Code,
                            DiagnosticCodes.UnknownName.Code),
                        ErrorCodes(file));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    private static string ErrorCodes(CheckedFile file) =>
        string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code));

    private static Diagnostic OnlyError(CheckedFile file, DiagnosticCodeInfo code)
    {
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(
            errors.Length == 1 && errors[0].Code == code.Code,
            $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(errors));
        return errors[0];
    }
}
