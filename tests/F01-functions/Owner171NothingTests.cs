using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class Owner171NothingTests
{
    private const string Say = "fn say() {\n    print(\"hi\")\n}\n\n";

    [Test(Smoke = true)]
    private static async Task D163_let_underscore_in_front_of_print_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let _ = print(\"hi\")");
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
    }

    [Test]
    private static async Task D163_let_underscore_in_front_of_a_user_function_that_gives_nothing_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Say + "fn main() {\n    let _ = say()\n    let _ = (say())\n}\n");
        Check.Equal("AGNI2023,AGNI2023", Codes(file));
        Check.Contains("'say' gives nothing back", file.AllDiagnostics.First().Message);
        string fixedText = ApplySafeFixes(file);
        Check.Equal(Say + "fn main() {\n    say()\n    (say())\n}\n", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task D163_fix_is_only_a_suggestion_when_it_would_drop_a_comment(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string comment = new string('/', 2) + " say hello";
        CheckedFile file = CheckBody("    let _ = " + comment + "\n        print(\"hi\")");
        Diagnostic d = Only(file, DiagnosticCodes.NothingToIgnore);
        Check.True(!d.Fixes.Single().IsMachineSafe, "the fix would remove the comment");
    }

    [Test]
    private static async Task D163_let_underscore_still_ignores_a_real_result_and_lowers(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn g() -> Int {\n    return 1\n}\n\nfn main() {\n    let _ = g()\n}\n");
        Accepted(file);
        CoreProgram program = CoreLowering.Lower(file);
        Check.True(program.Main!.Body[0] is CoreDo { Value: CoreCall { Function: "g" } }, "let _ is a Do of the call");
    }

    [Test(Smoke = true)]
    private static async Task D164_return_of_a_call_that_gives_nothing_is_an_error_split_by_the_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Say + "fn greet(loud: Bool) {\n    if loud {\n        return say()\n    }\n    print(\"quiet\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.NoValueToUse);
        Check.Equal("AGNI2022", d.Code, "D-164 counts as using a missing answer (D-160)");
        Check.Equal("say()", Underlined(d));
        Check.Contains("'say' gives nothing back either", d.Message);
        Check.True(d.Fixes.Single().IsMachineSafe, "splitting keeps the meaning");
        string fixedText = ApplySafeFixes(file);
        Check.Equal(Say + "fn greet(loud: Bool) {\n    if loud {\n        say()\n        return\n    }\n    print(\"quiet\")\n}\n", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task D164_return_print_in_main_and_in_a_test(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile main = CheckBody("    return print(\"bye\")");
        Only(main, DiagnosticCodes.NoValueToUse);
        Check.Equal("fn main() {\n    print(\"bye\")\n    return\n}\n", ApplySafeFixes(main));

        CheckedFile test = CheckText("test \"says hi\" {\n    return print(\"hi\")\n}\n");
        Diagnostic d = Only(test, DiagnosticCodes.NoValueToUse);
        Check.Contains("This test gives nothing back", d.Message);
        Check.Equal("test \"says hi\" {\n    print(\"hi\")\n    return\n}\n", ApplySafeFixes(test));
    }

    [Test]
    private static async Task D164_fix_keeps_windows_line_ends(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn main() {\r\n    return print(\"bye\")\r\n}\r\n");
        Only(file, DiagnosticCodes.NoValueToUse);
        Check.Equal("fn main() {\r\n    print(\"bye\")\r\n    return\r\n}\r\n", ApplySafeFixes(file));
    }

    [Test]
    private static async Task D164_plain_return_and_returning_a_value_are_unchanged(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Say + "fn main() {\n    say()\n    return\n}\n"));
        Diagnostic d = RejectedWith(Say + "fn f() -> Int {\n    return say()\n}\n", DiagnosticCodes.NoValueToUse);
        Check.Equal(0, d.Fixes.Count, "a function that gives an Int needs a value, not a split");
        Diagnostic wrong = RejectedWith("fn main() {\n    return 3\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("3", Underlined(wrong));
    }
}
