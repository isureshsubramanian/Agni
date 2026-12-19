using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class RulesCheckerTests
{
    [Test]
    private static Task Checker_language_rules_and_fixes(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D120 capitalised values are renamed to lower case with underscores",
                "let CountItems = 3\nprint(\"{CountItems}\")",
                CheckBody,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Contains("'count_items'", d.Fixes.Single().Title);
                    Accepted(CheckText(ApplySafeFixes(file)));

                    CheckedFile parameter = CheckText("fn twice(N: Int) -> Int {\n    return N * 2\n}\n");
                    Accepted(CheckText(ApplySafeFixes(parameter)));
                }),
            (
                "D125 unused result fix writes let underscore",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    double(4)\n}\n",
                CheckText,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.UnusedResult);
                    Check.Contains("let _ = ", d.Message);
                    Check.True(d.Fixes.All(f => !f.IsMachineSafe), "'let _ = ' is a suggestion, never applied by itself (D-294)");
                    Check.Equal("let _ = ", d.Fixes.Single().Edits.Single().Replacement, "the suggestion writes 'let _ = ' in front");
                }),
            (
                "D137 underscore is allowed as a loop value",
                "for _ in 0..3 {\n    print(\"hi\")\n}",
                CheckBody,
                static file =>
                {
                    Accepted(file);
                    BodyRejectedWith("for _ in 0..3 {\n    print(\"{_}\")\n}", DiagnosticCodes.ExpectedExpression);
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "D120 rename is only a suggestion when unclear",
                static () =>
                {
                    Diagnostic shouting = BodyRejectedWith("let ID = 3\nprint(\"{ID}\")", DiagnosticCodes.NameStyle);
                    Check.Equal(0, shouting.Fixes.Count, "ID could be i_d or id");

                    Diagnostic exported = RejectedWith(IntentLine + "pub fn Total() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
                    Check.True(!exported.Fixes.Single().IsMachineSafe, "a public name may be used by other files");

                    CheckedFile taken = CheckBody("let total = 1\nlet Total = 2\nprint(\"{total}{Total}\")");
                    Diagnostic clash = taken.Diagnostics.Single(d => d.Code == DiagnosticCodes.NameStyle.Code);
                    Check.True(!clash.Fixes.Single().IsMachineSafe, "'total' is already used");
                }),
            (
                "D125 underscore is never a readable name",
                static () =>
                {
                    Diagnostic read = BodyRejectedWith("let _ = 1\nprint(\"{_}\")", DiagnosticCodes.ExpectedExpression);
                    Check.Contains("'_' is not a value", read.Message);
                    Check.Equal("_", Underlined(read));
                    BodyRejectedWith("let _ = 1\nlet y = _ + 1", DiagnosticCodes.ExpectedExpression);
                    BodyRejectedWith("_(1)", DiagnosticCodes.ExpectedStatement);
                    CheckedFile file = CheckBody("var _ = 1");
                    Diagnostic d = Only(file, DiagnosticCodes.UnderscoreNotAName);
                    Check.True(d.Fixes.Single().IsMachineSafe, "'var' becomes 'let'");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "D128 no arithmetic on bytes",
                static () =>
                {
                    foreach (string expression in (string[])["a + b", "a * b", "a & b", "a << b", "-a", "~a"])
                    {
                        Diagnostic d = RejectedWith($"fn f(a: Byte, b: Byte) {{\n    let c = {expression}\n}}\n", DiagnosticCodes.OperatorNotForType);
                        Check.Contains(".to_int()", d.Message);
                    }
                }),
            (
                "D130 main with parameters or another result is an error",
                static () =>
                {
                    Diagnostic parameters = RejectedWith("fn main(n: Int) {\n}\n", DiagnosticCodes.MainShape);
                    Check.Equal("(n: Int)", Underlined(parameters));
                    Diagnostic result = RejectedWith("fn main() -> Text {\n    return \"x\"\n}\n", DiagnosticCodes.MainShape);
                    Check.Equal("-> Text", Underlined(result));
                    RejectedWith("fn main() -> Float {\n    return 1.0\n}\n", DiagnosticCodes.MainShape);
                }),
            (
                "D130 two mains is an error",
                static () =>
                {
                    Diagnostic d = RejectedWith("fn main() {\n}\nfn main() -> Int {\n    return 0\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
                    Check.Contains("exactly one 'main'", d.Message);
                    Check.Equal(1, d.Related.Count, "points to the first main");
                }),
            (
                "New rule codes are registered",
                static () =>
                {
                    foreach (DiagnosticCodeInfo code in (DiagnosticCodeInfo[])[DiagnosticCodes.LeadingZero, DiagnosticCodes.OneDeclarationPerLine, DiagnosticCodes.MainShape, DiagnosticCodes.NothingReturnWritten, DiagnosticCodes.TestNameNotFixed, DiagnosticCodes.TestNameUsedTwice, DiagnosticCodes.UnderscoreNotAName])
                    {
                        Check.True(DiagnosticCodes.Find(code.Code) == code, $"{code.Code} is registered");
                    }

                    Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "registry is well formed");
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
        (string Label, string Source, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D120 capitalised function is an error renamed everywhere",
                "fn Total() -> Int {\n    return 1\n}\nfn main() {\n    let t = Total()\n    print(\"{t}\")\n}\n",
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Equal(Severity.Error, d.Severity);
                    Check.Contains("Write 'total'", d.Message);
                    Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
                    Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the call");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "D120 lower case type name is an error with a safe fix",
                "fn f(x: int) -> text {\n    return \"{x}\"\n}\n",
                static file =>
                {
                    Check.Equal("AGNI2002,AGNI2002", Codes(file));
                    foreach (Diagnostic d in file.Diagnostics)
                    {
                        Check.Equal(Severity.Error, d.Severity);
                        Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
                    }

                    Check.Equal("fn f(x: Int) -> Text {\n    return \"{x}\"\n}\n", ApplySafeFixes(file));
                }),
            (
                "D125 let underscore ignores a result",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let _ = double(4)\n    let _ = double(5)\n    let _: Int = 3\n}\n",
                Accepted),
            (
                "D128 byte converts to int and compares",
                "fn widen(b: Byte) -> Int {\n    return b.to_int() + 1\n}\nfn less(a: Byte, b: Byte) -> Bool {\n    return a < b and a != b\n}\n",
                static file =>
                {
                    Accepted(file);
                    Check.True(file.Functions[0].ReturnType == AgniType.IntType, "to_int gives an Int");
                    BodyRejectedWith("let n = 3\nlet m = n.to_int()", DiagnosticCodes.TypeMismatch);
                }),
            (
                "D130 main shapes that are allowed",
                "fn main() {\n}\n",
                static file =>
                {
                    Accepted(file);
                    Accepted(CheckText("fn main() -> Int {\n    return 0\n}\n"));
                    Accepted(CheckText("fn helper() {\n}\n"));
                    Accepted(CheckText("async fn main() {\n}\n"));
                }),
            (
                "D133 two tests with one name is an error",
                "test \"adds\" {\n}\ntest \"other\" {\n}\ntest \"adds\" {\n}\n",
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.TestNameUsedTwice);
                    Check.Equal(file.Tree.File.Text.LastIndexOf("\"adds\"", StringComparison.Ordinal), d.Location.Span.Start, "the second test");
                    Check.Equal(5, d.Related.Single().Location.Span.Start, "points back to the first test");
                }),
            (
                "D134 arrow nothing is an error with a safe fix",
                "fn log(n: Int) -> Nothing {\n    print(\"{n}\")\n}\n",
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NothingReturnWritten);
                    Check.True(d.Fixes.Single().IsMachineSafe, "removing it is safe");
                    string fixedText = ApplySafeFixes(file);
                    Check.Equal("fn log(n: Int) {\n    print(\"{n}\")\n}\n", fixedText);
                    Accepted(CheckText(fixedText));
                    Only(CheckText("fn main() -> Nothing {\n}\n"), DiagnosticCodes.NothingReturnWritten);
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
                "D123 test name with inserted values is an error",
                static () =>
                {
                    Diagnostic d = RejectedWith("test \"adds {n}\" {\n}\n", DiagnosticCodes.TestNameNotFixed);
                    Check.Equal("\"adds {n}\"", Underlined(d));
                }),
            (
                "D129 texts are not ordered with less than",
                static () =>
                {
                    foreach (string op in (string[])["<", "<=", ">", ">="])
                    {
                        Diagnostic d = RejectedWith($"fn f(a: Text, b: Text) -> Bool {{\n    return a {op} b\n}}\n", DiagnosticCodes.OperatorNotForType);
                        Check.Contains("compare_text", d.Message);
                    }

                    Accepted(CheckText("fn same(a: Text, b: Text) -> Bool {\n    return a == b\n}\n"));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }
}
