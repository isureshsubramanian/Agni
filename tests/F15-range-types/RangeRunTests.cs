using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeRunTests
{
    private const string QuantityLine = "record Line {\n    quantity: Quantity\n}\n\n";

    private const string NestedQuantity = Quantity + "type SmallQty = Quantity where value <= 10\n\n";

    [Test(Smoke = true)]
    private static async Task Outside_text_that_does_not_fit_comes_back_as_a_failure_value(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("shop", cancellationToken).ConfigureAwait(false);
        await RunsAsync(
            "shop",
            source,
            "3 cost 750\n1000 cost 250000\n"
            + "refused: the value does not fit Quantity where " + Rule + "\n"
            + "refused: the value does not fit Quantity where " + Rule + "\n"
            + "refused: not a whole number: three\n",
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Checked_conversions_return_results(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("bases",
                "type Ratio = Float where value >= 0.0 and value <= 1.0\n\n"
                + "type Name = Text where value != \"\"\n\n"
                + "type Digit = Byte where value <= 9\n\n"
                + "fn main() {\n"
                + "    print(\"{Ratio.from(0.5)} {Ratio.from(1.5)}\")\n"
                + "    print(\"{Name.from(\"ana\")} {Name.from(\"\")}\")\n"
                + "    let seven: Byte = 7\n"
                + "    let twelve: Byte = 12\n"
                + "    print(\"{Digit.from(seven)} {Digit.from(twelve)}\")\n"
                + "}\n",
                "Ok(0.5) Err(\"the value does not fit Ratio where value >= 0.0 and value <= 1.0\")\n"
                + "Ok(\"ana\") Err(\"the value does not fit Name where value != \\\"\\\"\")\n"
                + "Ok(7) Err(\"the value does not fit Digit where value <= 9\")\n"),
            ("passon",
                Quantity + Parse
                + "fn quantity_of(text: Text) -> Result<Quantity, Text> {\n"
                + "    let n = match Parse(text) {\n        Ok(n) => n\n        Err(_) => return Err(\"not a number\")\n    }\n"
                + "    let q = Quantity.from(n)?\n"
                + "    return Ok(q)\n"
                + "}\n\n"
                + "fn main() {\n"
                + "    print(\"{quantity_of(\"12\")} {quantity_of(\"-4\")} {quantity_of(\"x\")}\")\n"
                + "}\n",
                "Ok(12) Err(\"the value does not fit Quantity where " + Rule + "\") Err(\"not a number\")\n"),
            ("rulecall", "fn positive(n: Int) -> Bool { return n > 0 }\ntype Positive = Int where positive(value)\nfn main() {\n    match Positive.from(0) {\n        Ok(n) => print(\"unexpected\")\n        Err(problem) => print(\"error\")\n    }\n}\n", "error\n"),
            ("rulestop", "type Share = Int where value != 0 and 10 / value > 1\nfn main() {\n    match Share.from(0) {\n        Ok(n) => print(\"unexpected\")\n        Err(problem) => print(\"error\")\n    }\n}\n", "error\n"),
            ("nestedfrom",
                NestedQuantity + "fn show(n: Int) {\n    match SmallQty.from(n) {\n        Ok(s) => print(\"ok {s}\")\n        Err(problem) => print(problem)\n    }\n}\n\nfn main() {\n    show(5)\n    show(0)\n    show(50)\n}\n",
                "ok 5\nthe value does not fit Quantity where " + Rule + "\nthe value does not fit SmallQty where value <= 10\n"),
        ];

        foreach (var row in cases)
        {
            await RunsAsync(row.Name, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(Smoke = true)]
    private static async Task Range_values_work_in_base_operations_and_assignments(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("inside",
                Quantity
                + "record Line {\n    name: Text\n    quantity: Quantity\n}\n\n"
                + "fn doubled(q: Quantity) -> Quantity {\n    return q * 2\n}\n\n"
                + "fn main() {\n"
                + "    let a: Quantity = 5\n"
                + "    var b: Quantity = a + 1\n"
                + "    b = doubled(b)\n"
                + "    let line = Line(name: \"tea\", quantity: 40)\n"
                + "    let maybe: Quantity? = Some(9)\n"
                + "    let picked: Quantity = if a > 3 { a } else { 1 }\n"
                + "    let many: List<Quantity> = [1, 2, a]\n"
                + "    print(\"{a} {b} {line.quantity} {maybe} {picked} {many.length}\")\n"
                + "}\n",
                "5 12 40 Some(9) 5 3\n"),
            ("operations",
                Quantity
                + "fn main() {\n"
                + "    let q: Quantity = 4\n"
                + "    let plain: Int = q\n"
                + "    var sum = 0\n"
                + "    for i in 0..q {\n        sum += i\n    }\n"
                + "    let items = [10, 20, 30, 40, 50]\n"
                + "    print(\"{q + plain} {-q} {q == 4} {q < 10} {q.to_float()} {sum} {items[q]} {q * q}\")\n"
                + "}\n",
                "8 -4 true true 4.0 6 50 16\n"),
            ("compound",
                Quantity
                + "record Stock {\n    left: Quantity\n}\n\n"
                + "fn main() {\n"
                + "    var q: Quantity = 10\n"
                + "    q += 5\n"
                + "    q *= 2\n"
                + "    var stock = Stock(left: 100)\n"
                + "    stock.left -= 99\n"
                + "    print(\"{q} {stock.left}\")\n"
                + "}\n",
                "30 1\n"),
            ("fits",
                Quantity + QuantityLine + "fn main() {\n    let line = Line(quantity: 4)\n    let qs: List<Quantity> = [1, 1000]\n    let q: Quantity? = Some(9)\n    print(\"{line.quantity} {qs.length} {q}\")\n}\n",
                "4 2 Some(9)\n"),
        ];

        foreach (var row in cases)
        {
            await RunsAsync(row.Name, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Range_types_work_with_functions_and_promises(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("pure",
                "fn is_even(n: Int) -> Bool\n{\n    return n >= 0 and n % 2 == 0\n}\n\n"
                + "type Even = Int where value >= 0 and is_even(value)\n\n"
                + "fn half(n: Even) -> Int\n    ensures result * 2 == n\n{\n    return n / 2\n}\n\n"
                + "fn main() {\n    print(\"{half(10)} {Even.from(3)} {Even.from(-2)} {Even.from(8)}\")\n}\n",
                "5 Err(\"the value does not fit Even where value >= 0 and is_even(value)\") Err(\"the value does not fit Even where value >= 0 and is_even(value)\") Ok(8)\n"),
            ("together",
                "type Quantity = Int where value >= 1 and value <= 1000\n\nrecord Basket {\n    count: Quantity\n\n    mut fn add(n: Int) {\n        count += n\n    }\n\n    fn twice() -> Quantity {\n        return count * 2\n    }\n}\n\nfn first<T>(xs: List<T>) -> T? {\n    if xs.length == 0 {\n        return None\n    }\n    return Some(xs[0])\n}\n\nfn pick(c: Bool, q: Quantity) -> Quantity {\n    let a = if c { q } else { 5 }\n    let b = match c {\n        true => 7\n        false => q\n    }\n    return a + b - q\n}\n\nasync fn later(q: Quantity) -> Quantity {\n    return q + 1\n}\n\nfn grow(q: Quantity) -> Int\n    requires q < 1000\n    ensures result > q\n{\n    return q + 1\n}\n\nasync fn main() {\n    var basket = Basket(count: 3)\n    mut basket.add(4)\n    let qs: List<Quantity> = [4, 5]\n    let m: Map<Text, Quantity> = [\"tea\": 3]\n    print(\"{basket} {basket.twice()} {first(qs)} {m.get(\"tea\")} {pick(true, 9)} {pick(false, 9)}\")\n    let w = await later(41)\n    print(\"{w} {grow(w)} {basket == Basket(count: 7)}\")\n}\n\ntest \"quantities\" {\n    let q: Quantity = 10\n    assert q * 2 == 20\n}\n",
                "Basket(count: 7) 14 Some(4) Some(3) 7 5\n42 43 true\n"),
        ];

        foreach (var row in cases)
        {
            await RunsAsync(row.Name, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
        }
    }
}
