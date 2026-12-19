using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedDataTests
{
    private const string Point = "record Point {\n    x: Int\n    y: Int\n}\n\n";

    private const string Shape = "choice Shape {\n    Circle(radius: Int)\n    Square(side: Int)\n    Dot\n}\n\n";

    [Test(Smoke = true)]
    private static async Task A_field_of_a_new_record_is_known(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Point + "fn on_axis(x: Int) -> Point\n    ensures result.x == x\n    ensures result.y == 0\n{\n    return Point(x: x, y: 0)\n}\n",
            cancellationToken);
        IsProved(report, "on_axis", "ensures result.x == x");
        IsProved(report, "on_axis", "ensures result.y == 0");
    }

    [Test]
    private static async Task Changing_one_field_keeps_the_others(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Point + "fn moved(p: Point, dx: Int) -> Point\n    requires dx >= 0 and dx <= 10\n    requires p.x >= 0 and p.x <= 1000\n    ensures result.x == p.x + dx\n    ensures result.y == p.y\n{\n    var q = p\n    q.x += dx\n    return q\n}\n",
            cancellationToken);
        IsProved(report, "moved", "ensures result.x == p.x + dx");
        IsProved(report, "moved", "ensures result.y == p.y");
        AllOverflowsProved(report, "moved");
    }

    [Test]
    private static async Task Equal_records_are_compared_field_by_field(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Point + "fn copy(p: Point) -> Point\n    requires p.x < 100\n    ensures result == p\n    ensures result != Point(x: p.x + 1, y: p.y)\n{\n    return Point(x: p.x, y: p.y)\n}\n",
            cancellationToken);
        IsProved(report, "copy", "ensures result == p");
        IsProved(report, "copy", "ensures result != Point(x: p.x + 1, y: p.y)");
    }

    [Test]
    private static async Task Every_case_of_a_match_is_followed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Shape + "fn corners(s: Shape) -> Int\n    ensures result >= 0 and result <= 4\n    ensures result != 4 or s != Dot\n{\n    match s {\n        Circle(radius) => return 0\n        Square(side) => return 4\n        Dot => return 1\n    }\n}\n",
            cancellationToken);
        IsProved(report, "corners", "ensures result >= 0 and result <= 4");
        IsProved(report, "corners", "ensures result != 4 or s != Dot");
    }

    [Test]
    private static async Task A_case_value_and_its_fields_are_known(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Shape + "fn round(r: Int) -> Shape\n    ensures result == Circle(radius: r)\n    ensures result != Dot\n{\n    return Circle(radius: r)\n}\n\n"
            + "fn radius_of(s: Shape) -> Int\n    requires s == Circle(radius: 5)\n    ensures result == 5\n{\n    match s {\n        Circle(radius) => return radius\n        else => return 0\n    }\n}\n",
            cancellationToken);
        IsProved(report, "round", "ensures result == Circle(radius: r)");
        IsProved(report, "round", "ensures result != Dot");
        IsProved(report, "radius_of", "ensures result == 5");
    }

    [Test]
    private static async Task A_record_function_is_proved_from_its_fields(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "record Line {\n    quantity: Int\n    cents: Int\n\n    fn doubled() -> Int\n        requires cents >= 0 and cents <= 1000\n        ensures result == cents * 2\n    {\n        return cents + cents\n    }\n}\n",
            cancellationToken);
        IsProved(report, "Line.doubled", "ensures result == cents * 2");
        AllOverflowsProved(report, "Line.doubled");
    }
}
