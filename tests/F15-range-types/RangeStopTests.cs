using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeStopTests
{
    [Test(Smoke = true)]
    private static async Task Invalid_values_stop_at_bindings_and_arguments(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("let",
                Quantity + "fn main() {\n    let fine: Quantity = 3\n    print(\"{fine}\")\n    let n = fine - 3\n    let q: Quantity = @n\n    print(\"never {q}\")\n}\n",
                "3\n",
                DoesNotFit("Quantity", Rule)),
            ("argument",
                Quantity + "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn main() {\n    print(\"{cost(500)}\")\n    print(\"{cost(@500 * 3)}\")\n}\n",
                "1000\n",
                DoesNotFit("Quantity", Rule)),
        ];

        foreach (var row in cases)
        {
            await StopsAsync(row.Name, row.Source, row.Output, row.Stop, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Invalid_values_stop_at_changes_returns_and_fields(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("compound",
                Quantity + "fn main() {\n    var q: Quantity = 999\n    q += 1\n    print(\"{q}\")\n    @q += 1\n    print(\"never\")\n}\n",
                "1000\n",
                DoesNotFit("Quantity", Rule)),
            ("return",
                "type Name = Text where value != \"\"\n\nfn tidy(text: Text) -> Name {\n    return @text\n}\n\nfn main() {\n    print(tidy(\"ana\"))\n    print(tidy(\"\"))\n}\n",
                "ana\n",
                DoesNotFit("Name", "value != \"\"")),
            ("field",
                Quantity + "record Line {\n    quantity: Quantity\n}\n\nfn main() {\n    let none = 0\n    let line = Line(quantity: @none)\n    print(\"never {line}\")\n}\n",
                string.Empty,
                DoesNotFit("Quantity", Rule)),
            ("fallback",
                "fn all_fine(n: Int) -> Bool {\n    let positive = n > 0\n    return positive\n}\n\ntype Pos = Int where all_fine(value)\n\nfn main() {\n    let ok: Pos = 3\n    print(\"{ok}\")\n    let bad: Pos = @0\n    print(\"never {bad}\")\n}\n",
                "3\n",
                DoesNotFit("Pos", "all_fine(value)")),
        ];

        foreach (var row in cases)
        {
            await StopsAsync(row.Name, row.Source, row.Output, row.Stop, cancellationToken).ConfigureAwait(false);
        }
    }
}
