using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class ByteLiteralTests
{
    private const string Program =
        "fn show(b: Byte) -> Byte {\n    return b\n}\n\n"
        + "fn third() -> Byte {\n    return 7\n}\n\n"
        + "fn main() {\n"
        + "    let a: Byte = 65\n"
        + "    var v: Byte = 0\n"
        + "    v = 255\n"
        + "    let z: Byte = -0\n"
        + "    let p: Byte = (9)\n"
        + "    print(\"{a} {v} {z} {p} {show(200)} {third()} {a == 65} {66 > a} {v < 100}\")\n"
        + "}\n";

    private const string Expected = "65 255 0 9 200 7 true true false\n";

    [Test]
    private static async Task Byte_literal_typing_and_execution(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] programs =
        [
            ("D195 the program runs compiled with byte values", "byte-literal", Program, Expected),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => CodeGenKit.PrintsAsync(row.Name, row.Source, row.Output, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "D195 the checker reads the literal as a byte",
                static (_) =>
                {
                    CheckedFile file = CheckBody("let a: Byte = 65\nprint(\"{a.to_int() + 1}\")");
                    Accepted(file);
                    return Task.CompletedTask;
                }),
            (
                "D195 the program runs in the interpreter with byte values",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync(Program, cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal(Expected, run.Output, "interpreted output");
                }),
            (
                "D195 the core form holds byte constants",
                static (_) =>
                {
                    CoreProgram program = CoreKit.Lower("fn main() {\n    let a: Byte = 65\n    print(\"{a}\")\n}\n");
                    Check.Contains("65", CorePrinter.Print(program));
                    return Task.CompletedTask;
                }),
            (
                "D195 a number outside 0 to 255 is an error",
                static (_) =>
                {
                    Diagnostic big = BodyRejectedWith("let b: Byte = 256\nprint(\"{b}\")", DiagnosticCodes.NumberDoesNotFitByte);
                    Check.Equal("AGNI2300", big.Code);
                    Check.Contains("256", big.Message);
                    Check.Equal("256", Underlined(big));
                    Diagnostic negative = BodyRejectedWith("let b: Byte = -1\nprint(\"{b}\")", DiagnosticCodes.NumberDoesNotFitByte);
                    Check.Equal("-1", Underlined(negative));
                    BodyRejectedWith("var b: Byte = 0\nb = 300\nprint(\"{b}\")", DiagnosticCodes.NumberDoesNotFitByte);
                    BodyRejectedWith("let b: Byte = 1\nprint(\"{b == 999}\")", DiagnosticCodes.NumberDoesNotFitByte);
                    RejectedWith("fn f() -> Byte {\n    return 1000\n}\n", DiagnosticCodes.NumberDoesNotFitByte);
                    RejectedWith("fn f(b: Byte) -> Byte {\n    return b\n}\nfn main() {\n    print(\"{f(256)}\")\n}\n", DiagnosticCodes.NumberDoesNotFitByte);
                    return Task.CompletedTask;
                }),
            (
                "D195 a computed int never becomes a byte",
                static (_) =>
                {
                    BodyRejectedWith("let n = 65\nlet b: Byte = n\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("let b: Byte = 60 + 5\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("let n = 65\nlet b: Byte = 1\nprint(\"{b == n}\")", DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("let b: Byte = 1.5\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
                    return Task.CompletedTask;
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
                "D195 a written number becomes a byte where a byte is expected",
                static () =>
                {
                    Accepted(CheckText(Program));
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
