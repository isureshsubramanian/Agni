using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CrashTests
{
    private const string LeavesEveryWay = "This 'if' is used as a value, but it never gives one";

    private static readonly string[] Accepted =
    [
        "fn f(c: Bool) -> Int {\n    let x = if c { if c { return 1 } else { return 2 } } else { 3 }\n    return x\n}\n\nfn main() {\n    print(\"{f(false)}\")\n}\n",
        "fn main() {\n    let c = true\n    let x = if c { 1 } else { if c { return } else { return } }\n    print(\"{x}\")\n}\n",
        "fn main() {\n    let b: Byte = 3\n    let x = if true { b } else { 4 }\n    print(\"{x}\")\n}\n",
        "fn main() {\n    let b: Byte = 3\n    let x = if false { b } else if true { (5) } else { -0 }\n    print(\"{x}\")\n}\n",
        "fn main() {\n    var y: Byte = 0\n    let b: Byte = 3\n    y = if true { b } else { 4 }\n    print(\"{y}\")\n}\n",
        "fn f(c: Bool) -> Int {\n    return if c { 1 } else { return 0 }\n}\n\nfn main() {\n    print(\"{f(true)}\")\n}\n",
        "fn main() {\n    for i in 0..3 {\n        let x = if i == 1 { continue } else { i }\n        print(\"{x}\")\n    }\n}\n",
        "fn main() {\n    let c = true\n    if c { return } else { return }\n}\n",
    ];

    private static readonly string[] Refused =
    [
        "fn pick(c: Bool) -> Int {\n    let x = if c { return 1 } else { return 2 }\n    return x\n}\n\nfn main() {\n}\n",
        "fn f(x: Nothing) {\n}\n\nfn main() {\n}\n",
        "fn main() {\n    let x: Nothing = print(\"a\")\n}\n",
        "fn main() {\n    var x: Nothing = print(\"a\")\n}\n",
        "fn main() {\n    let c = true\n    print(if c { return } else { return })\n}\n",
        "fn main() {\n    let c = true\n    print(\"{if c { return } else { return }}\")\n}\n",
        "fn main() {\n    let c = true\n    while (if c { return } else { return }) {\n    }\n}\n",
        "fn main() {\n    let c = true\n    assert if c { return } else { return }\n}\n",
        "fn main() {\n    var x = 1\n    x += if true { return } else { return }\n}\n",
        "fn main() {\n    var x = 1\n    x = if true { return } else { return }\n}\n",
        "fn main() {\n    let x = -(if true { return } else { return })\n}\n",
        "fn main() {\n    var i = 0\n    while i < 3 {\n        i += 1\n        let x = if i == 2 { continue } else { break }\n    }\n}\n",
        "fn f(c: Bool) -> Int {\n    return (if c { return 1 } else { return 2 })\n}\n\nfn main() {\n}\n",
        "fn main() {\n    let c = true\n    let _ = if c { return } else { return }\n}\n",
        "fn main() {\n    let b: Byte = 3\n    let x = if true { b } else { 300 }\n}\n",
        "foreign \"System.Console\" {\n    fn WriteLine(x: Nothing)\n}\n\nfn main() {\n}\n",
    ];

    [Test]
    private static async Task Branch_exit_and_nothing_value_regressions(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] programs =
        [
            ("A byte if with a literal branch compiles and runs", "crash-byte-if", Accepted[2], "3\n"),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => CodeGenKit.PrintsAsync(row.Name, row.Source, row.Output, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "An if value that leaves with break or continue is refused the same way",
                static (_) =>
                {
                    Diagnostic d = RejectedWith(Refused[11], DiagnosticCodes.NoValueToUse);
                    Check.Contains(LeavesEveryWay, d.Message);
                    Check.Contains("'break' or 'continue'", d.Message);
                    return Task.CompletedTask;
                }),
            (
                "Every value position of an if that always leaves reports one error",
                static (_) =>
                {
                    foreach (string source in Refused.Skip(4).Take(9))
                    {
                        Diagnostic d = RejectedWith(source, DiagnosticCodes.NoValueToUse);
                        Check.Contains(LeavesEveryWay, d.Message);
                        Check.Equal("if", Underlined(d), source);
                    }
                    return Task.CompletedTask;
                }),
            (
                "A parenthesised if that always returns is one error not a missing return too",
                static (_) =>
                {
                    Diagnostic d = RejectedWith(Refused[12], DiagnosticCodes.NoValueToUse);
                    Check.Contains(LeavesEveryWay, d.Message);
                    return Task.CompletedTask;
                }),
            (
                "D172 let underscore in front of an if that always leaves is AGNI2023 with the safe fix",
                static (_) =>
                {
                    CheckedFile file = CheckText(Refused[13]);
                    Diagnostic d = Only(file, DiagnosticCodes.NothingToIgnore);
                    Check.True(d.Fixes.Single().IsMachineSafe, "removing 'let _ = ' keeps the meaning");
                    string fixedText = ApplySafeFixes(file);
                    Check.Equal("fn main() {\n    let c = true\n    if c { return } else { return }\n}\n", fixedText);
                    CheckerKit.Accepted(CheckText(fixedText));
                    return Task.CompletedTask;
                }),
            (
                "A let or var declared as Nothing is one AGNI2024 and no follow on error",
                static (_) =>
                {
                    Diagnostic let = RejectedWith(Refused[2], DiagnosticCodes.NothingIsNotAValueType);
                    Check.Contains("A 'let' value cannot have the type Nothing", let.Message);
                    Diagnostic var = RejectedWith(Refused[3], DiagnosticCodes.NothingIsNotAValueType);
                    Check.Contains("A 'var' variable cannot have the type Nothing", var.Message);
                    BodyRejectedWith("    let _: Nothing = print(\"a\")", DiagnosticCodes.NothingIsNotAValueType);
                    CheckedFile used = CheckText("fn f(x: Nothing) -> Int {\n    let y = x\n    return 1\n}\n\nfn main() {\n    print(\"{f(1)}\")\n}\n");
                    Check.Equal("AGNI2024", Codes(used), "uses of the broken parameter are not reported again (D-193)");
                    return Task.CompletedTask;
                }),
            (
                "A binding parameter of type Nothing is AGNI2024",
                static (_) =>
                {
                    Diagnostic[] errors = [.. CheckText(Refused[15]).AllDiagnostics.Where(d => d.Severity == Severity.Error)];
                    Check.Equal("AGNI2024", string.Join(",", errors.Select(d => d.Code)), "the only error");
                    Check.Contains("A binding's parameter cannot have the type Nothing", errors[0].Message);
                    return Task.CompletedTask;
                }),
            (
                "A function without an arrow still gives nothing and runs",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync("fn say() {\n    print(\"hi\")\n}\n\nfn main() {\n    say()\n}\n", cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("hi\n", run.Output);
                }),
            (
                "A byte literal in a later branch of a byte if is taken as a byte",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync(Accepted[3], cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("5\n", run.Output);
                    Diagnostic d = RejectedWith(Refused[14], DiagnosticCodes.NumberDoesNotFitByte);
                    Check.Equal("300", Underlined(d));
                }),
            (
                "D90 an inner if that always returns ends a value block like return does",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync(Accepted[0], cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("3\n", run.Output);
                    CoreKit.Run other = await CoreKit.RunAsync(Accepted[1], cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(other);
                    Check.Equal("1\n", other.Output);
                }),
            (
                "Everything the checker accepts here lowers and runs and everything else is refused",
                static async cancellationToken =>
                {
                    foreach (string source in Accepted)
                    {
                        CheckedFile file = CheckText(source);
                        CheckerKit.Accepted(file);
                        CoreProgram program = CoreLowering.Lower(file);
                        Check.True(program.Main is not null, "lowered: " + source);
                        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
                        CoreKit.Finished(run);
                    }

                    foreach (string source in Refused)
                    {
                        CheckedFile file = CheckText(source);
                        Check.True(file.HasErrors, "refused with an error: " + source);
                    }
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "An if used as a value whose every block returns is refused at the if",
                static () =>
                {
                    Diagnostic d = RejectedWith(Refused[0], DiagnosticCodes.NoValueToUse);
                    Check.Equal("if", Underlined(d));
                    Check.Equal(2, d.Location.Start.Line, "line of the 'if'");
                    Check.Contains(LeavesEveryWay, d.Message);
                    Check.Contains("Write the 'if' as a statement", d.Message);
                }),
            (
                "A parameter of type Nothing is AGNI2024 at the type",
                static () =>
                {
                    Diagnostic d = RejectedWith(Refused[1], DiagnosticCodes.NothingIsNotAValueType);
                    Check.Equal("AGNI2024", d.Code);
                    Check.Equal("Nothing", Underlined(d));
                    Check.Contains("A parameter cannot have the type Nothing", d.Message);
                    Check.True(DiagnosticCodes.Find("AGNI2024") is { Title: "'Nothing' is not the type of a value" }, "AGNI2024 is registered");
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
