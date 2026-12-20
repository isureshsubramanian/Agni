using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class BehaviourCheckerTests
{
    private const string Say = "fn say() {\n    print(\"hi\")\n}\n\n";

    [Test]
    private static Task Nothing_values_and_branch_exits(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("using values and calls that give nothing", Using_values_and_calls_that_give_nothing),
                ("discarding and returning calls that give nothing", Owner171NothingTests.Discarding_and_returning_calls_that_give_nothing),
                ("branch exit and nothing value regressions", CrashTests.Branch_exit_and_nothing_value_regressions),
            ],
            cancellationToken);

    private static Task Using_values_and_calls_that_give_nothing(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "Storing the result of a user function that gives nothing is an error",
                static () =>
                {
                    Diagnostic d = RejectedWith(Say + "fn main() {\n    var x = say()\n}\n", DiagnosticCodes.NoValueToUse);
                    Check.Equal("say()", Underlined(d));
                    Check.Contains("'say' gives nothing back", d.Message);
                }),
            (
                "Passing inserting or comparing nothing is an error",
                static () =>
                {
                    Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    print(say())\n}\n", DiagnosticCodes.NoValueToUse)), "as an argument");
                    Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    print(\"{say()}\")\n}\n", DiagnosticCodes.NoValueToUse)), "inserted in text");
                    Check.Equal("say()", Underlined(RejectedWith(Say + "fn main() {\n    if say() {\n        print(\"x\")\n    }\n}\n", DiagnosticCodes.NoValueToUse)), "as a condition");
                    Check.Equal("say()", Underlined(RejectedWith(Say + "fn f() -> Int {\n    return say()\n}\n", DiagnosticCodes.NoValueToUse)), "returned from a function that gives an Int");
                    Check.Equal("AGNI2022,AGNI2022", Codes(CheckText(Say + "fn main() {\n    let same = say() == say()\n}\n")), "compared");
                    Check.Equal("AGNI2022", Codes(CheckText(Say + "fn main() {\n    let x = (say())\n}\n")), "in brackets");
                }),
            (
                "An if value whose branches give nothing is an error",
                static () =>
                {
                    Check.Equal(
                        "AGNI2022",
                        Codes(CheckText(Say + "fn main() {\n    let x = if true { say() } else { print(\"b\") }\n}\n")),
                        "D-172 and D-193: the 'if' gives nothing, reported once");
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Storing the result of print is an error",
                static (_) =>
                {
                    Diagnostic d = BodyRejectedWith("    let x = print(\"a\")", DiagnosticCodes.NoValueToUse);
                    Check.Equal("print(\"a\")", Underlined(d));
                    Check.Contains("'print' gives nothing back", d.Message);
                    Check.Equal("AGNI2022", d.Code, "code");
                    Check.True(DiagnosticCodes.Find("AGNI2022") is { Title: "No value to use" }, "AGNI2022 is registered");
                    return Task.CompletedTask;
                }),
            (
                "Calls that give nothing still stand alone",
                static async cancellationToken =>
                {
                    string source = Say + "fn twice() {\n    say()\n    (say())\n    say()\n    return\n}\n\nfn main() {\n    say()\n    twice()\n    print(\"done\")\n}\n";
                    CheckedFile file = CheckText(source);
                    Accepted(file);
                    CoreProgram program = CoreLowering.Lower(file);
                    Check.Contains("return", CoreKit.Printed(program, "twice"));
                    CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("hi\nhi\nhi\nhi\ndone\n", run.Output, "output");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
