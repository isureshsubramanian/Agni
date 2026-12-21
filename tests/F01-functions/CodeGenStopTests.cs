using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenStopTests
{
    [Test]
    private static async Task Compiled_stops_report_the_operation_and_location(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output, string Error)[] stops =
        [
            (
                "Multiply overflow inside recursion names the line",
                "mulovf",
                "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(21)}\")\n}\n",
                string.Empty,
                "Agni stopped the program: whole-number overflow in 21 * 2432902008176640000 at mulovf.agni:5:14"),
            (
                "Division by zero stops",
                "divzero",
                "fn main() {\n    let zero = 0\n    print(\"{7 / zero}\")\n}\n",
                string.Empty,
                "Agni stopped the program: division by zero in 7 / 0 at divzero.agni:3:15"),
            (
                "Remainder by zero stops",
                "remzero",
                "fn main() {\n    let zero = 0\n    print(\"{7 % zero}\")\n}\n",
                string.Empty,
                "Agni stopped the program: division by zero in 7 % 0 at remzero.agni:3:15"),
            (
                "Negating the smallest whole number stops",
                "negovf",
                "fn main() {\n    let low = -9223372036854775807 - 1\n    let flipped = -low\n    print(\"{flipped}\")\n}\n",
                string.Empty,
                "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at negovf.agni:3:19"),
            (
                "Compound assignment overflow points at the operator",
                "compoundovf",
                "fn main() {\n    var x = 9223372036854775807\n    x += 1\n}\n",
                string.Empty,
                "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at compoundovf.agni:3:7"),
            (
                "Rounding a decimal too big for Int stops",
                "roundbig",
                "fn main() {\n    let huge = 1.0e300\n    let n = huge.round()\n    print(\"{n}\")\n}\n",
                string.Empty,
                "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at roundbig.agni:3:18"),
            (
                "Rounding not a number stops",
                "roundnan",
                "fn main() {\n    let nan = 0.0 / 0.0\n    let n = nan.round()\n    print(\"{n}\")\n}\n",
                string.Empty,
                "Agni stopped the program: decimal does not fit in a whole number in (NaN).round() at roundnan.agni:3:17"),
            (
                "Self-calls nested too deep stop with the agni message, not a stack overflow",
                "deepself",
                "fn count(n: Int) -> Int {\n    if n <= 0 {\n        return 0\n    }\n    return count(n - 1) + 1\n}\n\nfn main() {\n    print(\"{count(1000)}\")\n    print(\"{count(100000000)}\")\n}\n",
                "1000\n",
                "Agni stopped the program: out of stack: calls nested too deep in count at deepself.agni:1:4"),
        ];
        await FunctionRows.RunAsync(
            stops,
            static row => row.Label,
            static (row, token) => CodeGenKit.StopsAsync(row.Name, row.Source, row.Output, row.Error, token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output, string Error)[] stops =
        [
            (
                "Add overflow stops with the agni message",
                "addovf",
                "fn main() {\n    let big = 9223372036854775807\n    print(\"before\")\n    let total = big + 1\n    print(\"{total}\")\n}\n",
                "before\n",
                "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at addovf.agni:4:21"),
            (
                "Failing assert stops the program",
                "assertfail",
                "fn main() {\n    let x = 2\n    print(\"start\")\n    assert x == 3\n    print(\"never\")\n}\n",
                "start\n",
                "Agni stopped the program: assert failed in x == 3 at assertfail.agni:4:5"),
        ];
        await FunctionRows.RunAsync(
            stops,
            static row => row.Label,
            static (row, token) => CodeGenKit.StopsAsync(row.Name, row.Source, row.Output, row.Error, token),
            cancellationToken).ConfigureAwait(false);
    }
}
