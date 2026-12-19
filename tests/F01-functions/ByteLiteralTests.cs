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

    [Test(Smoke = true)]
    private static async Task D195_a_written_number_becomes_a_byte_where_a_byte_is_expected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Program));
    }

    [Test]
    private static async Task D195_the_checker_reads_the_literal_as_a_byte(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let a: Byte = 65\nprint(\"{a.to_int() + 1}\")");
        Accepted(file);
    }

    [Test]
    private static async Task D195_the_program_runs_in_the_interpreter_with_byte_values(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(Program, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(Expected, run.Output, "interpreted output");
    }

    [Test]
    private static Task D195_the_program_runs_compiled_with_byte_values(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync("byte-literal", Program, Expected, cancellationToken);

    [Test]
    private static async Task D195_the_core_form_holds_byte_constants(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower("fn main() {\n    let a: Byte = 65\n    print(\"{a}\")\n}\n");
        Check.Contains("65", CorePrinter.Print(program));
    }

    [Test]
    private static async Task D195_a_number_outside_0_to_255_is_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task D195_a_computed_int_never_becomes_a_byte(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let n = 65\nlet b: Byte = n\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("let b: Byte = 60 + 5\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("let n = 65\nlet b: Byte = 1\nprint(\"{b == n}\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("let b: Byte = 1.5\nprint(\"{b}\")", DiagnosticCodes.TypeMismatch);
    }
}
