using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeRunTests
{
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
    private static Task The_checked_conversion_works_for_every_kind_of_base(CancellationToken cancellationToken) =>
        RunsAsync(
            "bases",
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
            + "Ok(7) Err(\"the value does not fit Digit where value <= 9\")\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Inside_Agni_a_plain_value_is_accepted_wherever_the_range_type_is_wanted(CancellationToken cancellationToken) =>
        RunsAsync(
            "inside",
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
            "5 12 40 Some(9) 5 3\n",
            cancellationToken);

    [Test]
    private static Task A_range_value_is_used_like_its_base_in_every_operation(CancellationToken cancellationToken) =>
        RunsAsync(
            "operations",
            Quantity
            + "fn main() {\n"
            + "    let q: Quantity = 4\n"
            + "    let plain: Int = q\n"
            + "    var sum = 0\n"
            + "    for i in 0..q {\n        sum += i\n    }\n"
            + "    let items = [10, 20, 30, 40, 50]\n"
            + "    print(\"{q + plain} {-q} {q == 4} {q < 10} {q.to_float()} {sum} {items[q]} {q * q}\")\n"
            + "}\n",
            "8 -4 true true 4.0 6 50 16\n",
            cancellationToken);

    [Test]
    private static Task Changing_a_range_variable_in_place_keeps_its_rule(CancellationToken cancellationToken) =>
        RunsAsync(
            "compound",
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
            "30 1\n",
            cancellationToken);

    [Test]
    private static Task A_rule_may_call_a_function_without_side_effects_and_promises_see_the_value(CancellationToken cancellationToken) =>
        RunsAsync(
            "pure",
            "fn is_even(n: Int) -> Bool\n    requires n >= 0\n{\n    return n % 2 == 0\n}\n\n"
            + "type Even = Int where value >= 0 and is_even(value)\n\n"
            + "fn half(n: Even) -> Int\n    ensures result * 2 == n\n{\n    return n / 2\n}\n\n"
            + "fn main() {\n    print(\"{half(10)} {Even.from(3)} {Even.from(-2)} {Even.from(8)}\")\n}\n",
            "5 Err(\"the value does not fit Even where value >= 0 and is_even(value)\") Err(\"the value does not fit Even where value >= 0 and is_even(value)\") Ok(8)\n",
            cancellationToken);

    [Test]
    private static Task The_failure_value_must_be_handled_and_can_be_passed_on_with_a_question_mark(CancellationToken cancellationToken) =>
        RunsAsync(
            "passon",
            Quantity + Parse
            + "fn quantity_of(text: Text) -> Result<Quantity, Text> {\n"
            + "    let n = match Parse(text) {\n        Ok(n) => n\n        Err(_) => return Err(\"not a number\")\n    }\n"
            + "    let q = Quantity.from(n)?\n"
            + "    return Ok(q)\n"
            + "}\n\n"
            + "fn main() {\n"
            + "    print(\"{quantity_of(\"12\")} {quantity_of(\"-4\")} {quantity_of(\"x\")}\")\n"
            + "}\n",
            "Ok(12) Err(\"the value does not fit Quantity where " + Rule + "\") Err(\"not a number\")\n",
            cancellationToken);

    [Test]
    private static Task Range_types_work_in_records_generics_async_functions_promises_and_tests(CancellationToken cancellationToken) =>
        RunsAsync(
            "together",
            "type Quantity = Int where value >= 1 and value <= 1000\n\nrecord Basket {\n    count: Quantity\n\n    mut fn add(n: Int) {\n        count += n\n    }\n\n    fn twice() -> Quantity {\n        return count * 2\n    }\n}\n\nfn first<T>(xs: List<T>) -> T? {\n    if xs.length == 0 {\n        return None\n    }\n    return Some(xs[0])\n}\n\nfn pick(c: Bool, q: Quantity) -> Quantity {\n    let a = if c { q } else { 5 }\n    let b = match c {\n        true => 7\n        false => q\n    }\n    return a + b - q\n}\n\nasync fn later(q: Quantity) -> Quantity {\n    return q + 1\n}\n\nfn grow(q: Quantity) -> Int\n    requires q < 1000\n    ensures result > q\n{\n    return q + 1\n}\n\nasync fn main() {\n    var basket = Basket(count: 3)\n    mut basket.add(4)\n    let qs: List<Quantity> = [4, 5]\n    let m: Map<Text, Quantity> = [\"tea\": 3]\n    print(\"{basket} {basket.twice()} {first(qs)} {m.get(\"tea\")} {pick(true, 9)} {pick(false, 9)}\")\n    let w = await later(41)\n    print(\"{w} {grow(w)} {basket == Basket(count: 7)}\")\n}\n\ntest \"quantities\" {\n    let q: Quantity = 10\n    assert q * 2 == 20\n}\n",
            "Basket(count: 7) 14 Some(4) Some(3) 7 5\n42 43 true\n",
            cancellationToken);
}
