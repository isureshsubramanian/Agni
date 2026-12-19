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
    private static async Task Unsatisfiable_rules_are_refused_when_the_checker_can_prove_it(CancellationToken cancellationToken)
    {
        DiagnosticCase[] cases =
        [
            new("disjoint bounds",
                "type Between = Int where value > 5 and value < 3\n", DiagnosticCodes.RangeRuleNeverHolds,
                Message: "No value meets the rule of Between",
                NoFix: true),
            new("self inequality",
                "type Never = Int where value != value\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("excluded point",
                "type Point = Int where value == 4 and value != 4\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("reversed bounds",
                "type Flipped = Int where 3 > value and value > 5\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("byte out of range",
                "type Huge = Byte where value.to_int() > 300\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("shifted interval",
                "type Shifted = Int where value >= 0 and value <= 100 and value + 200 < 50\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("impossible alternatives",
                "type Both = Int where (value > 5 and value < 3) or (value < 0 and value > 0)\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("constant false",
                "type Off = Int where false\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("parent and child conflict",
                Small + "type Big = Small where value > 20\n", DiagnosticCodes.RangeRuleNeverHolds,
                Message: "No value meets the rule of Big",
                AdditionalMessage: "Small ('value >= 1 and value <= 9')"),
            new("impossible parent",
                "type Empty = Int where value > 5 and value < 3\n\ntype Child = Empty where value > 0\n", DiagnosticCodes.RangeRuleNeverHolds,
                Message: "Empty"),
            new("compatible parent",
                Small + "type Low = Small where value <= 3\n"),
            new("separate intervals",
                "type Odd = Int where value < 3 or value > 5\n"),
            new("float contradiction",
                "type Ratio = Float where value > 5.0 and value < 3.0\n"),
            new("text contradiction",
                "type Name = Text where value != value\n"),
            new("remainder",
                "type Step = Int where value % 7 == 3 and value < 3\n"),
            new("rule with call",
                "fn big(n: Int) -> Bool {\n    return n > 5\n}\n\ntype Called = Int where big(value) and value < 3\n"),
            new("single possible value",
                "type One = Int where value >= 4 and value <= 4\n"),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    [Test]
    private static async Task Inferred_and_written_nested_types_keep_the_expected_rules(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("mixed inference", Mixed_values_infer_the_plain_type),
            ("written nested type", A_written_nested_type_keeps_the_rule),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Mixed_values_infer_the_plain_type(CancellationToken cancellationToken)
    {
        DiagnosticCase[] cases =
        [
            new("nested mixed values",
                Small + "type Tiny = Small where value <= 3\n\ntype Other = Int where value >= 5\n\n" + Wants
                + "fn main() {\n    let s: Small = 3\n    let t: Tiny = 2\n    let o: Other = 50\n    let n = 0\n"
                + "    print(\"{want_flat([s, o])} {want_flat([s, t])} {want([[s], [n]])} {want([[s], [t]])} {want([[n], [s]])}\")\n"
                + "    print(\"{want_map([\"a\": [s], \"b\": [n]])} {want_flat(if n > 1 { [s] } else { [n] })} {keep([[s], [s]])}\")\n}\n"),
            new("later range values",
                Small + Wants + "fn main() {\n    let s: Small = 3\n    let ys = [s, s]\n    var x = s\n    x = ys[0]\n    bump(mut x)\n"
                + "    var z = s\n    z = x\n    bump(mut z)\n    print(\"{x} {z}\")\n}\n"),
            new("later written value",
                Small + Wants + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n}\n"),
            new("compound assignment",
                Small + Wants + "fn main() {\n    let s: Small = 3\n    var y = s\n    y += 1\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch,
                Message: "this is Int"),
            new("plain assignment",
                Small + Wants + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var y = s\n    y = n\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch),
            new("propagated plain assignment",
                Small + Wants + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var a = s\n    var b = s\n    b = a\n    a = n\n    bump(mut b)\n}\n", DiagnosticCodes.TypeMismatch),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    private static Task A_written_nested_type_keeps_the_rule(CancellationToken cancellationToken) =>
        StopsAsync(
            "d278written",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    print(\"{s}\")\n    let xs: List<List<Small>> = [[s], [@n]]\n    print(\"never {xs}\")\n}\n",
            "3\n",
            DoesNotFit("Small", "value >= 1 and value <= 9"),
            cancellationToken);

}
