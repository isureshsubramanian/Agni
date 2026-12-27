using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeRunTests
{
    private const string QuantityLine = "record Line {\n    quantity: Quantity\n}\n\n";

    private const string NestedQuantity = Quantity + "type SmallQty = Quantity where value <= 10\n\n";

    [Test(Smoke = true)]
    private static async Task Range_conversions_operations_and_promises_run_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Name, string? Source, string Output)[] cases =
        [
            ("generic range widening",
                """
                type Small = Int where value >= 0 and value <= 10
                type Other = Int where value >= 20
                record Pair<T> {
                    first: T
                    second: T
                }
                choice Either<T> {
                    Both(first: T, second: T)
                }
                fn pick<T>(a: T, b: T) -> T { return b }
                fn small_value() -> Small { return 4 }
                async fn later<T>(a: T, b: T) -> T { return b }
                async fn boxed<T>(a: T, b: T) -> List<T> { return [a, b] }
                async fn main() {
                    let small = small_value()
                    let other: Other = 30
                    let pair = Pair(first: small_value(), second: 50)
                    let reverse = Pair(first: 50, second: small)
                    let both = Both(first: small, second: 50)
                    let late = await later(small, 50)
                    let kept: List<Small> = await boxed(small, 7)
                    print("{pick(small, 50)} {pick(50, small)} {pick(small, other)} {pick(other, small)}")
                    print("{pair.second} {reverse.second} {both} {late} {kept.length}")
                }
                """, "50 4 30 4\n50 4 Both(first: 4, second: 50) 50 2\n"),
            ("generic range destinations",
                """
                type Small = Int where value >= 0 and value <= 10
                record Pair<T> {
                    first: T
                    second: T
                }
                fn pick<T: Ordered>(a: T, b: T) -> T { return b }
                fn same<T>(a: T) -> T { return a }
                fn with_option<T>(a: T, b: T?, c: T) -> T { return c }
                fn boxed<T>(a: T, b: T) -> List<T> { return [a, b] }
                fn wanted(a: Small) -> List<Small> { return boxed(a, 9) }
                fn nested<T>(a: T, b: List<T?>) -> T { return a }
                fn wrapped<T>(a: T, b: List<T>?, c: T) -> T { return c }
                fn via_value<T>(a: T, transform: fn(T) -> T, b: T) -> T { return transform(b) }
                fn main() {
                    let small: Small = 4
                    let typed: Pair<Small> = Pair(first: small, second: 6)
                    let explicit = Pair<Small>(first: 7, second: small)
                    let f: fn(Small, Small) -> Small = pick
                    let items: List<Small?> = [Some(small)]
                    let same_type: List<Small> = [pick(small, small)]
                    let range: Small = pick(5, small)
                    print("{typed.second} {explicit.first} {f(8, small)} {nested(7, items)}")
                    print("{with_option(small, Some(small), 60)} {via_value(small, same, 50)}")
                    print("{wanted(small)} {same_type} {range} {wrapped(small, Some(same_type), 7)}")
                }
                """, "6 7 4 7\n60 50\n[4, 9] [4] 4 7\n"),
            ("shop", null,
                "3 cost 750\n1000 cost 250000\n"
                + "refused: the value does not fit Quantity where " + Rule + "\n"
                + "refused: the value does not fit Quantity where " + Rule + "\n"
                + "refused: not a whole number: three\n"),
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
            await TestRows.RunAsync(row.Name, async token =>
            {
                string source = row.Source ?? await SampleAsync(row.Name, token).ConfigureAwait(false);
                await RunsAsync(row.Name, source, row.Output, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
