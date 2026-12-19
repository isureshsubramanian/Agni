using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeStopTests
{
    [Test(Smoke = true)]
    private static Task A_value_that_breaks_the_rule_inside_Agni_stops_the_program_at_the_value(CancellationToken cancellationToken) =>
        StopsAsync(
            "let",
            Quantity + "fn main() {\n    let fine: Quantity = 3\n    print(\"{fine}\")\n    let n = fine - 3\n    let q: Quantity = @n\n    print(\"never {q}\")\n}\n",
            "3\n",
            DoesNotFit("Quantity", Rule),
            cancellationToken);

    [Test]
    private static Task An_argument_that_breaks_the_rule_stops_at_the_argument(CancellationToken cancellationToken) =>
        StopsAsync(
            "argument",
            Quantity + "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn main() {\n    print(\"{cost(500)}\")\n    print(\"{cost(@500 * 3)}\")\n}\n",
            "1000\n",
            DoesNotFit("Quantity", Rule),
            cancellationToken);

    [Test]
    private static Task A_change_in_place_that_breaks_the_rule_stops_at_the_changed_variable(CancellationToken cancellationToken) =>
        StopsAsync(
            "compound",
            Quantity + "fn main() {\n    var q: Quantity = 999\n    q += 1\n    print(\"{q}\")\n    @q += 1\n    print(\"never\")\n}\n",
            "1000\n",
            DoesNotFit("Quantity", Rule),
            cancellationToken);

    [Test]
    private static Task A_returned_value_that_breaks_the_rule_stops_at_the_return_value(CancellationToken cancellationToken) =>
        StopsAsync(
            "return",
            "type Name = Text where value != \"\"\n\nfn tidy(text: Text) -> Name {\n    return @text\n}\n\nfn main() {\n    print(tidy(\"ana\"))\n    print(tidy(\"\"))\n}\n",
            "ana\n",
            DoesNotFit("Name", "value != \"\""),
            cancellationToken);

    [Test]
    private static Task A_field_that_breaks_the_rule_stops_where_the_record_is_made(CancellationToken cancellationToken) =>
        StopsAsync(
            "field",
            Quantity + "record Line {\n    quantity: Quantity\n}\n\nfn main() {\n    let none = 0\n    let line = Line(quantity: @none)\n    print(\"never {line}\")\n}\n",
            string.Empty,
            DoesNotFit("Quantity", Rule),
            cancellationToken);
}
