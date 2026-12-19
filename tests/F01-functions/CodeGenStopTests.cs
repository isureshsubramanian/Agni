using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenStopTests
{
    [Test(Smoke = true)]
    private static Task Add_overflow_stops_with_the_agni_message(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "addovf",
            "fn main() {\n    let big = 9223372036854775807\n    print(\"before\")\n    let total = big + 1\n    print(\"{total}\")\n}\n",
            "before\n",
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at addovf.agni:4:21",
            cancellationToken);

    [Test]
    private static Task Multiply_overflow_inside_recursion_names_the_line(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "mulovf",
            "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(21)}\")\n}\n",
            string.Empty,
            "Agni stopped the program: whole-number overflow in 21 * 2432902008176640000 at mulovf.agni:5:14",
            cancellationToken);

    [Test]
    private static Task Division_by_zero_stops(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "divzero",
            "fn main() {\n    let zero = 0\n    print(\"{7 / zero}\")\n}\n",
            string.Empty,
            "Agni stopped the program: division by zero in 7 / 0 at divzero.agni:3:15",
            cancellationToken);

    [Test]
    private static Task Remainder_by_zero_stops(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "remzero",
            "fn main() {\n    let zero = 0\n    print(\"{7 % zero}\")\n}\n",
            string.Empty,
            "Agni stopped the program: division by zero in 7 % 0 at remzero.agni:3:15",
            cancellationToken);

    [Test]
    private static Task Negating_the_smallest_whole_number_stops(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "negovf",
            "fn main() {\n    let low = -9223372036854775807 - 1\n    let flipped = -low\n    print(\"{flipped}\")\n}\n",
            string.Empty,
            "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at negovf.agni:3:19",
            cancellationToken);

    [Test]
    private static Task Compound_assignment_overflow_points_at_the_operator(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "compoundovf",
            "fn main() {\n    var x = 9223372036854775807\n    x += 1\n}\n",
            string.Empty,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at compoundovf.agni:3:7",
            cancellationToken);

    [Test]
    private static Task Rounding_a_decimal_too_big_for_Int_stops(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "roundbig",
            "fn main() {\n    let huge = 1.0e300\n    let n = huge.round()\n    print(\"{n}\")\n}\n",
            string.Empty,
            "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at roundbig.agni:3:18",
            cancellationToken);

    [Test]
    private static Task Rounding_not_a_number_stops(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "roundnan",
            "fn main() {\n    let nan = 0.0 / 0.0\n    let n = nan.round()\n    print(\"{n}\")\n}\n",
            string.Empty,
            "Agni stopped the program: decimal does not fit in a whole number in (NaN).round() at roundnan.agni:3:17",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Failing_assert_stops_the_program(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "assertfail",
            "fn main() {\n    let x = 2\n    print(\"start\")\n    assert x == 3\n    print(\"never\")\n}\n",
            "start\n",
            "Agni stopped the program: assert failed in x == 3 at assertfail.agni:4:5",
            cancellationToken);
}
