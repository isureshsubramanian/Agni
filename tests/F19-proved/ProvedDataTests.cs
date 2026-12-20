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
