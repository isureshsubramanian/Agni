using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class BehaviourCheckerTests
{
    private const string Say = "fn say() {\n    print(\"hi\")\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Storing_the_result_of_print_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = BodyRejectedWith("    let x = print(\"a\")", DiagnosticCodes.NoValueToUse);
        Check.Equal("print(\"a\")", Underlined(d));
        Check.Contains("'print' gives nothing back", d.Message);
        Check.Equal("AGNI2022", d.Code, "code");
        Check.True(DiagnosticCodes.Find("AGNI2022") is { Title: "No value to use" }, "AGNI2022 is registered");
    }

    [Test]
    private static async Task Storing_the_result_of_a_user_function_that_gives_nothing_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic d = RejectedWith(Say + "fn main() {\n    var x = say()\n}\n", DiagnosticCodes.NoValueToUse);
        Check.Equal("say()", Underlined(d));
        Check.Contains("'say' gives nothing back", d.Message);
    }

    [Test]
    private static async Task Passing_inserting_or_comparing_nothing_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    print(say())\n}\n", DiagnosticCodes.NoValueToUse)), "as an argument");
        Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    print(\"{say()}\")\n}\n", DiagnosticCodes.NoValueToUse)), "inserted in text");
        Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    if say() {\n        print(\"x\")\n    }\n}\n", DiagnosticCodes.NoValueToUse)), "as a condition");
        Check.Equal("say()", Underlined(RejectedWith(Say + "fn f() -> Int {\n    return say()\n}\n", DiagnosticCodes.NoValueToUse)), "returned from a function that gives an Int");
        Check.Equal("AGNI2022,AGNI2022", Codes(CheckText(Say + "fn main() {\n    let same = say() == say()\n}\n")), "compared");
        Check.Equal("AGNI2022", Codes(CheckText(Say + "fn main() {\n    let x = (say())\n}\n")), "in brackets");
    }

    [Test]
    private static async Task An_if_value_whose_branches_give_nothing_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "AGNI2022",
            Codes(CheckText(Say + "fn main() {\n    let x = if true { say() } else { print(\"b\") }\n}\n")),
            "D-172 and D-193: the 'if' gives nothing, reported once");
    }

    [Test(Smoke = true)]
    private static async Task Calls_that_give_nothing_still_stand_alone(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string source = Say + "fn twice() {\n    say()\n    (say())\n    say()\n    return\n}\n\nfn main() {\n    say()\n    twice()\n    print(\"done\")\n}\n";
        CheckedFile file = CheckText(source);
        Accepted(file);
        CoreProgram program = CoreLowering.Lower(file);
        Check.Contains("return", CoreKit.Printed(program, "twice"));
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("hi\nhi\nhi\nhi\ndone\n", run.Output, "output");
    }
}
