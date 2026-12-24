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

    internal static async Task Byte_literal_typing_and_execution(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] programs =
        [
            ("D195 the program runs compiled with byte values", "byte-literal", Program, Expected),
            ("with values produce bytes", "byte-with",
                "keeper Cell { var n: Int }\nfn pick(k: Cell) -> Byte { return with k { (255) } }\n"
                + "fn main() {\n    let k = Cell(n: 0)\n    let b: Byte = with k { 1 }\n    print(\"{b} {pick(k)}\")\n}\n",
                "1 255\n"),
            ("if and match values produce bytes", "byte-branches",
                "type Small = Byte where value < 10\n"
                + "fn pick(x: Bool, n: Int) -> Byte {\n"
                + "    let b: Byte = if x { 1 } else { 2 }\n"
                + "    let s: Small = if x { 3 } else { 9 }\n"
                + "    let m: Byte = match n {\n        0 => 10\n        1 => if x { 20 } else { -0 }\n        else => (255)\n    }\n"
                + "    let mixed = match x {\n        true => 4\n        false => b\n    }\n"
                + "    return if x { m } else { if n == 0 { s } else { mixed } }\n"
                + "}\n"
                + "fn main() {\n    print(\"{pick(true, 1)} {pick(false, 0)} {pick(false, 2)}\")\n}\n",
                "20 9 2\n"),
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
            (
                "if and match branches accept written byte literals and check each range",
                static () =>
                {
                    Accepted(CheckText(
                        "type Small = Byte where value < 10\n"
                        + "fn f(x: Bool, n: Int) -> Byte {\n"
                        + "    let b: Byte = if x { 1 } else { 2 }\n"
                        + "    let s: Small = if x { 3 } else { 9 }\n"
                        + "    let m = match x {\n        true => 4\n        false => b\n    }\n"
                        + "    return match n {\n        0 => 10\n        1 => if x { 20 } else { -0 }\n        else => m\n    }\n"
                        + "}\n"));
                    CheckedFile outOfRange = CheckText(
                        "fn f(x: Bool) -> Byte {\n"
                        + "    let a: Byte = if x { -1 } else { 256 }\n"
                        + "    return match x {\n        true => 1\n        false => 300\n    }\n"
                        + "}\n");
                    Check.Equal("AGNI2300,AGNI2300,AGNI2300", Codes(outOfRange), "every out-of-range branch number is reported");
                    RejectedWith(
                        "type Small = Byte where value < 10\nfn main() {\n    let x = true\n    let a: Small = if x { 1 } else { 12 }\n    print(\"{a}\")\n}\n",
                        DiagnosticCodes.WrittenValueBreaksRule);
                    BodyRejectedWith("let x = true\nlet n = 5\nlet b: Byte = if x { 1 } else { n }\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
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
