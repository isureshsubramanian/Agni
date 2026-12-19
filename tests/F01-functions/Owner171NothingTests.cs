using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class Owner171NothingTests
{
    private const string Say = "fn say() {\n    print(\"hi\")\n}\n\n";

    [Test]
    private static Task Discarding_and_returning_calls_that_give_nothing(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D163 let underscore in front of a user function that gives nothing is an error",
                Say + "fn main() {\n    let _ = say()\n    let _ = (say())\n}\n",
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI2023,AGNI2023", Codes(file));
                    Check.Contains("'say' gives nothing back", file.AllDiagnostics.First().Message);
                    string fixedText = ApplySafeFixes(file);
                    Check.Equal(Say + "fn main() {\n    say()\n    (say())\n}\n", fixedText);
                    Accepted(CheckText(fixedText));
                }),
            (
                "D163 let underscore still ignores a real result and lowers",
                "fn g() -> Int {\n    return 1\n}\n\nfn main() {\n    let _ = g()\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    CoreProgram program = CoreLowering.Lower(file);
                    Check.True(program.Main!.Body[0] is CoreDo { Value: CoreCall { Function: "g" } }, "let _ is a Do of the call");
                }),
            (
                "D164 return print in main and in a test",
                "    return print(\"bye\")",
                CheckBody,
                static main =>
                {
                    Only(main, DiagnosticCodes.NoValueToUse);
                    Check.Equal("fn main() {\n    print(\"bye\")\n    return\n}\n", ApplySafeFixes(main));

                    CheckedFile test = CheckText("test \"says hi\" {\n    return print(\"hi\")\n}\n");
                    Diagnostic d = Only(test, DiagnosticCodes.NoValueToUse);
                    Check.Contains("This test gives nothing back", d.Message);
                    Check.Equal("test \"says hi\" {\n    print(\"hi\")\n    return\n}\n", ApplySafeFixes(test));
                }),
            (
                "D164 fix keeps windows line ends",
                "fn main() {\r\n    return print(\"bye\")\r\n}\r\n",
                CheckText,
                static file =>
                {
                    Only(file, DiagnosticCodes.NoValueToUse);
                    Check.Equal("fn main() {\r\n    print(\"bye\")\r\n    return\r\n}\r\n", ApplySafeFixes(file));
                }),
            (
                "D164 plain return and returning a value are unchanged",
                Say + "fn main() {\n    say()\n    return\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    Diagnostic d = RejectedWith(Say + "fn f() -> Int {\n    return say()\n}\n", DiagnosticCodes.NoValueToUse);
                    Check.Equal(0, d.Fixes.Count, "a function that gives an Int needs a value, not a split");
                    Diagnostic wrong = RejectedWith("fn main() {\n    return 3\n}\n", DiagnosticCodes.TypeMismatch);
                    Check.Equal("3", Underlined(wrong));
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
                "D163 fix is only a suggestion when it would drop a comment",
                static () =>
                {
                    string comment = new string('/', 2) + " say hello";
                    CheckedFile file = CheckBody("    let _ = " + comment + "\n        print(\"hi\")");
                    Diagnostic d = Only(file, DiagnosticCodes.NothingToIgnore);
                    Check.True(!d.Fixes.Single().IsMachineSafe, "the fix would remove the comment");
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
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D163 let underscore in front of print is an error",
                "    let _ = print(\"hi\")",
                CheckBody,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NothingToIgnore);
                    Check.Equal("AGNI2023", d.Code, "code");
                    Check.Equal(Severity.Error, d.Severity);
                    Check.Equal("let _ =", Underlined(d));
                    Check.Contains("'print' gives nothing back", d.Message);
                    Check.True(d.Fixes.Single().IsMachineSafe, "removing 'let _ = ' keeps the meaning");
                    string fixedText = ApplySafeFixes(file);
                    Check.Equal("fn main() {\n    print(\"hi\")\n}\n", fixedText);
                    Accepted(CheckText(fixedText));
                    Check.True(DiagnosticCodes.Find("AGNI2023") is { Title: "Nothing to ignore" }, "AGNI2023 is registered");
                }),
            (
                "D164 return of a call that gives nothing is an error split by the fix",
                Say + "fn greet(loud: Bool) {\n    if loud {\n        return say()\n    }\n    print(\"quiet\")\n}\n",
                CheckText,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NoValueToUse);
                    Check.Equal("AGNI2022", d.Code, "D-164 counts as using a missing answer (D-160)");
                    Check.Equal("say()", Underlined(d));
                    Check.Contains("'say' gives nothing back either", d.Message);
                    Check.True(d.Fixes.Single().IsMachineSafe, "splitting keeps the meaning");
                    string fixedText = ApplySafeFixes(file);
                    Check.Equal(Say + "fn greet(loud: Bool) {\n    if loud {\n        say()\n        return\n    }\n    print(\"quiet\")\n}\n", fixedText);
                    Accepted(CheckText(fixedText));
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        return Task.CompletedTask;
    }
}
