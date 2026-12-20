using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedDataTests
{
    private const string Point = "record Point {\n    x: Int\n    y: Int\n}\n\n";

    private const string Shape = "choice Shape {\n    Circle(radius: Int)\n    Square(side: Int)\n    Dot\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Data_proof_cases(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("new record",
                    Point + "fn on_axis(x: Int) -> Point\n    ensures result.x == x\n    ensures result.y == 0\n{\n    return Point(x: x, y: 0)\n}\n",
                    [
                        new("on_axis", "ensures result.x == x"),
                        new("on_axis", "ensures result.y == 0")
                    ]),
                new("field mutation",
                    Point + "fn moved(p: Point, dx: Int) -> Point\n    requires dx >= 0 and dx <= 10\n    requires p.x >= 0 and p.x <= 1000\n    ensures result.x == p.x + dx\n    ensures result.y == p.y\n{\n    var q = p\n    q.x += dx\n    return q\n}\n",
                    [
                        new("moved", "ensures result.x == p.x + dx"),
                        new("moved", "ensures result.y == p.y")
                    ], OverflowFunction: "moved"),
                new("field-by-field equality",
                    Point + "fn copy(p: Point) -> Point\n    requires p.x < 100\n    ensures result == p\n    ensures result != Point(x: p.x + 1, y: p.y)\n{\n    return Point(x: p.x, y: p.y)\n}\n",
                    [
                        new("copy", "ensures result == p"),
                        new("copy", "ensures result != Point(x: p.x + 1, y: p.y)")
                    ]),
                new("record method",
                    "record Line {\n    quantity: Int\n    cents: Int\n\n    fn doubled() -> Int\n        requires cents >= 0 and cents <= 1000\n        ensures result == cents * 2\n    {\n        return cents + cents\n    }\n}\n",
                    [
                        new("Line.doubled", "ensures result == cents * 2")
                    ], OverflowFunction: "Line.doubled"),
                new("exhaustive match",
                    Shape + "fn corners(s: Shape) -> Int\n    ensures result >= 0 and result <= 4\n    ensures result != 4 or s != Dot\n{\n    match s {\n        Circle(radius) => return 0\n        Square(side) => return 4\n        Dot => return 1\n    }\n}\n",
                    [
                        new("corners", "ensures result >= 0 and result <= 4"),
                        new("corners", "ensures result != 4 or s != Dot")
                    ]),
                new("construction and matching",
                    Shape + "fn round(r: Int) -> Shape\n    ensures result == Circle(radius: r)\n    ensures result != Dot\n{\n    return Circle(radius: r)\n}\n\n"
                    + "fn radius_of(s: Shape) -> Int\n    requires s == Circle(radius: 5)\n    ensures result == 5\n{\n    match s {\n        Circle(radius) => return radius\n        else => return 0\n    }\n}\n",
                    [
                        new("round", "ensures result == Circle(radius: r)"),
                        new("round", "ensures result != Dot"),
                        new("radius_of", "ensures result == 5")
                    ]),
                new("list items keep their item type's limits",
                    "type Level = Int where value >= 0 and value <= 100\n\n"
                    + "fn top(xs: List<Level>) -> Int\n    requires xs.length > 0\n    ensures result <= 100\n{\n    return xs[0]\n}\n\n"
                    + "fn sum2(xs: List<Level>) -> Int\n    requires xs.length >= 2\n    ensures result >= 0 and result <= 200\n{\n    return xs[0] + xs[1]\n}\n\n"
                    + "fn first_byte(xs: List<Byte>) -> Int\n    requires xs.length > 0\n    ensures result <= 255\n{\n    return xs[0].to_int()\n}\n",
                    [
                        new("top", "ensures result <= 100"),
                        new("sum2", "ensures result >= 0 and result <= 200"),
                        new("first_byte", "ensures result <= 255")
                    ], OverflowFunction: "sum2", Replay: true),
                new("an item rule never assumed for a promise read outside the list",
                    "fn low(n: Int) -> Bool {\n    return n < 3\n}\n\ntype Never = Int where value > 5 and low(value)\n\n"
                    + "fn pick(xs: List<Never>) -> Int\n    ensures xs[0] == 7\n{\n    return 0\n}\n\nfn main() {\n    print(\"{pick([])}\")\n}\n",
                    [
                        new("pick", "ensures xs[0] == 7", "the prover found a case it could not rule out")
                    ]),
                new("a slice needs a valid source before its item rule applies",
                    "fn low(n: Int) -> Bool { return n < 3 }\ntype Never = Int where value > 5 and low(value)\n"
                    + "fn pick(xs: List<Never>) -> Int\n    ensures xs[0..1][0] == 7\n{\n    return 0\n}\n\nfn main() {\n    print(\"{pick([])}\")\n}\n",
                    [new("pick", "ensures xs[0..1][0] == 7", "the prover found a case it could not rule out")]),
                new("nested slices also need a valid source",
                    "fn low(n: Int) -> Bool { return n < 3 }\ntype Never = Int where value > 5 and low(value)\n"
                    + "fn pick(xs: List<Never>) -> Int\n    ensures xs[0..2][0..1][0] == 7\n{\n    return 0\n}\n",
                    [new("pick", "ensures xs[0..2][0..1][0] == 7", "the prover found a case it could not rule out")]),
                new("sort results have ordinary list length bounds",
                    "fn order(xs: List<Int>) -> List<Int>\n    ensures result.length >= 0\n{\n    return sort(xs)\n}\n",
                    [new("order", "ensures result.length >= 0")], Replay: true),
                new("a whole-number list item halved cannot overflow",
                    "fn halves(xs: List<Int>) -> Int\n    requires xs.length >= 1\n{\n    return xs[0] / 2\n}\n",
                    [], OverflowFunction: "halves", Replay: true),
                new("range rules of choice case fields",
                    "type Cents = Int where value >= 0 and value <= 10000000\n\ntype Percent = Int where value >= 0 and value <= 100\n\ntype OrderCents = Int where value >= 0 and value <= 10000000000000\n\n"
                    + "choice Discount {\n    NoDiscount\n    PercentOff(percent: Percent)\n    AmountOff(cents: Cents)\n}\n\n"
                    + "fn discount_amount(amount: OrderCents, discount: Discount) -> Int\n    ensures result >= 0 and result <= amount\n"
                    + "{\n    return match discount {\n        NoDiscount => 0\n        PercentOff(p) => amount * p / 100\n        AmountOff(c) => if c > amount { amount } else { c }\n    }\n}\n\n"
                    + "fn pick(discount: Discount) -> Int\n    ensures result >= 0 and result <= 10000000\n    ensures match discount {\n        NoDiscount => result == 0\n        PercentOff(p) => result >= 0 and result <= 100\n        AmountOff(c) => result >= 0 and result <= 10000000\n    }\n"
                    + "{\n    return match discount {\n        NoDiscount => 0\n        PercentOff(p) => p\n        AmountOff(c) => c\n    }\n}\n",
                    [
                        new("discount_amount", "ensures result >= 0 and result <= amount"),
                        new("pick", "ensures result >= 0 and result <= 10000000"),
                        new("pick", "ensures match discount { NoDiscount => result == 0 PercentOff(p) => result >= 0 and result <= 100 AmountOff(c) => result >= 0 and result <= 10000000 }")
                    ], OverflowFunction: "discount_amount", Replay: true),
            ],
            cancellationToken);
    }
}
