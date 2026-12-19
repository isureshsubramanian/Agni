using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision277Tests
{
    private const string Small = "type Small = Int where value >= 1 and value <= 9\n\n";

    private const string Wants =
        "fn want(xs: List<List<Int>>) -> Int {\n    return xs.length\n}\n\n"
        + "fn want_flat(xs: List<Int>) -> Int {\n    return xs.length\n}\n\n"
        + "fn want_map(m: Map<Text, List<Int>>) -> Int {\n    return m.length\n}\n\n"
        + "fn keep(xs: List<List<Small>>) -> Int {\n    return xs.length\n}\n\n"
        + "fn bump(mut x: Small) {\n    x = 2\n}\n\n";

    [Test]
    private static async Task A_rule_that_no_value_meets_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic between = OnlyError("type Between = Int where value > 5 and value < 3\n", DiagnosticCodes.RangeRuleNeverHolds);
        Check.Contains("No value meets the rule of Between", between.Message);
        Check.True(between.Fixes.Count == 0, "no fix is offered");
        OnlyError("type Never = Int where value != value\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Point = Int where value == 4 and value != 4\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Flipped = Int where 3 > value and value > 5\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Huge = Byte where value.to_int() > 300\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Shifted = Int where value >= 0 and value <= 100 and value + 200 < 50\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Both = Int where (value > 5 and value < 3) or (value < 0 and value > 0)\n", DiagnosticCodes.RangeRuleNeverHolds);
        OnlyError("type Off = Int where false\n", DiagnosticCodes.RangeRuleNeverHolds);
    }

    [Test]
    private static async Task A_rule_with_parents_counts_the_parents_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic big = OnlyError(Small + "type Big = Small where value > 20\n", DiagnosticCodes.RangeRuleNeverHolds);
        Check.Contains("No value meets the rule of Big", big.Message);
        Check.Contains("Small ('value >= 1 and value <= 9')", big.Message);
        Diagnostic parent = OnlyError("type Empty = Int where value > 5 and value < 3\n\ntype Child = Empty where value > 0\n", DiagnosticCodes.RangeRuleNeverHolds);
        Check.Contains("Empty", parent.Message);
        NoErrors(Small + "type Low = Small where value <= 3\n");
    }

    [Test]
    private static async Task A_rule_that_cannot_be_worked_out_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Odd = Int where value < 3 or value > 5\n");
        NoErrors("type Ratio = Float where value > 5.0 and value < 3.0\n");
        NoErrors("type Name = Text where value != value\n");
        NoErrors("type Step = Int where value % 7 == 3 and value < 3\n");
        NoErrors("fn big(n: Int) -> Bool {\n    return n > 5\n}\n\ntype Called = Int where big(value) and value < 3\n");
        NoErrors("type One = Int where value >= 4 and value <= 4\n");
    }

    [Test]
    private static async Task Different_range_types_over_one_base_take_the_plain_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Small + "type Tiny = Small where value <= 3\n\ntype Other = Int where value >= 5\n\n" + Wants
            + "fn main() {\n    let s: Small = 3\n    let t: Tiny = 2\n    let o: Other = 50\n    let n = 0\n"
            + "    print(\"{want_flat([s, o])} {want_flat([s, t])} {want([[s], [n]])} {want([[s], [t]])} {want([[n], [s]])}\")\n"
            + "    print(\"{want_map([\"a\": [s], \"b\": [n]])} {want_flat(if n > 1 { [s] } else { [n] })} {keep([[s], [s]])}\")\n}\n");
    }

    [Test]
    private static Task Nested_lists_mixing_a_range_value_and_a_plain_number_never_stop(CancellationToken cancellationToken) =>
        RunsAsync(
            "d278nested",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    let xs = [[s], [n]]\n    let m = [\"a\": [s], \"b\": [n]]\n"
                + "    let ys = if n > 1 { [s] } else { [n] }\n    print(\"{xs} {m} {ys}\")\n}\n",
            "[[3], [0]] [\"a\": [3], \"b\": [0]] [0]\n",
            cancellationToken);

    [Test]
    private static Task A_written_nested_type_keeps_the_rule(CancellationToken cancellationToken) =>
        StopsAsync(
            "d278written",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    print(\"{s}\")\n    let xs: List<List<Small>> = [[s], [@n]]\n    print(\"never {xs}\")\n}\n",
            "3\n",
            DoesNotFit("Small", "value >= 1 and value <= 9"),
            cancellationToken);

    [Test]
    private static async Task A_var_keeps_its_range_type_when_every_later_value_has_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Small + Wants + "fn main() {\n    let s: Small = 3\n    let ys = [s, s]\n    var x = s\n    x = ys[0]\n    bump(mut x)\n"
            + "    var z = s\n    z = x\n    bump(mut z)\n    print(\"{x} {z}\")\n}\n");
    }

    [Test]
    private static async Task A_var_given_a_plain_value_holds_the_plain_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic added = OnlyError(Small + Wants + "fn main() {\n    let s: Small = 3\n    var y = s\n    y += 1\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("this is Int", added.Message);
        OnlyError(Small + Wants + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var y = s\n    y = n\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
        OnlyError(Small + Wants + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
        OnlyError(Small + Wants + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var a = s\n    var b = s\n    b = a\n    a = n\n    bump(mut b)\n}\n", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static Task A_var_given_a_plain_value_never_stops(CancellationToken cancellationToken) =>
        RunsAsync(
            "d279plain",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    var a = s\n    var b = s\n    b = a\n    a = n\n    b = a\n    print(\"{a} {b}\")\n}\n",
            "0 0\n",
            cancellationToken);
}
