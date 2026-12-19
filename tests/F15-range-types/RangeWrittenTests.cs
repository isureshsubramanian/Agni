using Agni.Core;
using Agni.Diagnostics;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeWrittenTests
{
    private const string Line = "record Line {\n    quantity: Quantity\n}\n\n";

    [Test(Smoke = true)]
    private static async Task A_written_number_that_breaks_the_rule_is_refused_before_running(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic zero = OnlyError(Quantity + "fn main() {\n    let q: Quantity = 0\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Equal("0", Underlined(zero), "underlined");
        Check.Contains("The value 0 does not fit Quantity where " + Rule, zero.Message);
        Check.Equal("-5", Underlined(OnlyError(Quantity + "fn main() {\n    let q: Quantity = -5\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "negated");
        Check.Equal("1001", Underlined(OnlyError(Quantity + "fn main() {\n    var q: Quantity = 5\n    q = 1001\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "assigned");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    print(\"{cost(0)}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "argument");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn one() -> Quantity {\n    return 0\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "returned");
        NoErrors(Quantity + "fn main() {\n    let a: Quantity = 1\n    let b: Quantity = 1000\n    print(\"{a + b}\")\n}\n");
    }

    [Test]
    private static async Task Text_decimal_and_byte_values_are_worked_out_too(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic text = OnlyError("type Name = Text where value != \"\"\n\nfn main() {\n    let n: Name = \"\"\n    print(n)\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value \"\" does not fit Name where value != \"\"", text.Message);
        NoErrors("type Name = Text where value != \"\"\n\nfn main() {\n    let n: Name = \"ana\"\n    print(n)\n}\n");
        Diagnostic fraction = OnlyError("type Ratio = Float where value >= 0.0 and value <= 1.0\n\nfn main() {\n    let r: Ratio = 1.5\n    print(\"{r}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 1.5 does not fit Ratio", fraction.Message);
        NoErrors("type Ratio = Float where value >= 0.0 and value <= 1.0\n\nfn main() {\n    let r: Ratio = 0.25\n    print(\"{r}\")\n}\n");
        Diagnostic small = OnlyError("type Small = Byte where value < 10\n\nfn main() {\n    let s: Small = 12\n    print(\"{s}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 12 does not fit Small where value < 10", small.Message);
        NoErrors("type Small = Byte where value < 10\n\nfn main() {\n    let s: Small = 7\n    print(\"{s}\")\n}\n");
    }

    [Test]
    private static async Task A_written_value_is_found_inside_some_ok_lists_and_record_fields(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn main() {\n    let q: Quantity? = Some(0)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "Some");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn main() {\n    let q: Result<Quantity, Text> = Ok(0)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "Ok");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn main() {\n    let qs: List<Quantity> = [1, 0, 3]\n    print(\"{qs.length}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "list item");
        Check.Equal("0", Underlined(OnlyError(Quantity + Line + "fn main() {\n    let line = Line(quantity: 0)\n    print(\"{line}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "record field");
        NoErrors(Quantity + Line + "fn main() {\n    let line = Line(quantity: 4)\n    let qs: List<Quantity> = [1, 2]\n    let q: Quantity? = Some(9)\n    print(\"{line.quantity} {qs.length} {q}\")\n}\n");
    }

    [Test]
    private static async Task A_written_value_that_fits_needs_no_run_time_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Quantity + "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn main() {\n    let q: Quantity = 7\n    print(\"{cost(q)} {cost(500)}\")\n}\n");
        string main = CoreKit.Printed(program, "main");
        Check.True(!main.Contains("check rangerule", StringComparison.Ordinal), "no check left in main:\n" + main);
    }

    [Test]
    private static async Task A_rule_that_calls_a_function_is_worked_out_when_the_function_is_a_single_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string rule = "fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\ntype Pos = Int where positive(value)\n\n";
        Check.Equal("0", Underlined(OnlyError(rule + "fn main() {\n    let p: Pos = 0\n    print(\"{p}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "refused");
        NoErrors(rule + "fn main() {\n    let p: Pos = 3\n    print(\"{p}\")\n}\n");
        Check.True(!CoreKit.Printed(CoreKit.Lower(rule + "fn main() {\n    let p: Pos = 3\n    print(\"{p}\")\n}\n"), "main").Contains("check rangerule", StringComparison.Ordinal), "worked out, no check");
    }

    [Test]
    private static async Task A_rule_that_cannot_be_worked_out_falls_back_to_the_run_time_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string slow = "fn all_fine(n: Int) -> Bool {\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return n > 0\n}\n\ntype Pos = Int where all_fine(value)\n\n";
        NoErrors(slow + "fn main() {\n    let p: Pos = 0\n    print(\"{p}\")\n}\n");
        string main = CoreKit.Printed(CoreKit.Lower(slow + "fn main() {\n    let p: Pos = 3\n    print(\"{p}\")\n}\n"), "main");
        Check.Contains("check rangerule", main);
    }

    [Test]
    private static Task A_fallback_check_still_stops_when_the_program_runs(CancellationToken cancellationToken) =>
        StopsAsync(
            "fallback",
            "fn all_fine(n: Int) -> Bool {\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return n > 0\n}\n\ntype Pos = Int where all_fine(value)\n\nfn main() {\n    let ok: Pos = 3\n    print(\"{ok}\")\n    let bad: Pos = @0\n    print(\"never {bad}\")\n}\n",
            "3\n",
            DoesNotFit("Pos", "all_fine(value)"),
            cancellationToken);

    [Test]
    private static Task Written_values_that_fit_run_without_checks(CancellationToken cancellationToken) =>
        RunsAsync(
            "fits",
            Quantity + Line + "fn main() {\n    let line = Line(quantity: 4)\n    let qs: List<Quantity> = [1, 1000]\n    let q: Quantity? = Some(9)\n    print(\"{line.quantity} {qs.length} {q}\")\n}\n",
            "4 2 Some(9)\n",
            cancellationToken);

    private static Diagnostic OnlyError(string text, DiagnosticCodeInfo code) => RangeKit.OnlyError(text, code);
}
