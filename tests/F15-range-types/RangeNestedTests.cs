using Agni.Core;
using Agni.Diagnostics;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeNestedTests
{
    private const string Small = "type SmallQty = Quantity where value <= 10\n\n";

    private const string Both = Quantity + Small;

    [Test(Smoke = true)]
    private static async Task Nested_ranges_check_the_rules_that_are_still_needed(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("parent and child rules", A_range_over_a_range_must_meet_both_rules),
            ("forward base declaration", The_base_may_be_declared_after_the_range_over_it),
            ("widening", A_small_value_is_used_where_the_base_is_wanted_without_a_check),
            ("narrowing", A_base_value_given_where_the_small_type_is_wanted_is_checked_by_the_own_rule_only),
            ("runtime stop", A_nested_range_stop_names_the_rule_that_failed),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_range_over_a_range_must_meet_both_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors(Both + "fn main() {\n    let s: SmallQty = 5\n    print(\"{s}\")\n}\n");
        Diagnostic own = OnlyError(Both + "fn main() {\n    let s: SmallQty = 11\n    print(\"{s}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 11 does not fit SmallQty where value <= 10", own.Message);
        Diagnostic parent = OnlyError(Both + "fn main() {\n    let s: SmallQty = 0\n    print(\"{s}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 0 does not fit Quantity where " + Rule, parent.Message);
    }

    private static async Task The_base_may_be_declared_after_the_range_over_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors(Small + Quantity + "fn main() {\n    let s: SmallQty = 5\n    print(\"{s}\")\n}\n");
        CoreRangeType[] types = [.. CoreKit.Lower(Small + Quantity + "fn main() {\n    let s: SmallQty = 5\n    print(\"{s}\")\n}\n").RangeTypes];
        Check.Equal("SmallQty,Quantity", string.Join(",", types.Select(t => t.Name)), "source order");
        Check.Equal("Quantity", types[0].Parent, "parent of SmallQty");
        Check.True(types[1].Parent is null, "Quantity has none");
    }

    private static async Task A_small_value_is_used_where_the_base_is_wanted_without_a_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string source = Both + "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn main() {\n    let s: SmallQty = 5\n    print(\"{cost(s)}\")\n}\n";
        NoErrors(source);
        Check.True(!CoreKit.Printed(CoreKit.Lower(source), "main").Contains("check rangerule", StringComparison.Ordinal), "no check anywhere in main");
    }

    private static async Task A_base_value_given_where_the_small_type_is_wanted_is_checked_by_the_own_rule_only(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string source = Both + "fn small(q: Quantity) -> SmallQty {\n    return q\n}\n\nfn plain(n: Int) -> SmallQty {\n    return n\n}\n";
        NoErrors(source);
        CoreProgram program = CoreKit.Lower(source);
        string small = CoreKit.Printed(program, "small");
        Check.Contains("check rangerule (call SmallQty$rule q)", small);
        Check.True(!small.Contains("Quantity$rule", StringComparison.Ordinal), "the base rule already holds:\n" + small);
        string plain = CoreKit.Printed(program, "plain");
        int first = plain.IndexOf("Quantity$rule", StringComparison.Ordinal);
        int second = plain.IndexOf("SmallQty$rule", StringComparison.Ordinal);
        Check.True(first >= 0 && second > first, "plain value: the base rule first, then its own:\n" + plain);
    }

    private static async Task A_nested_range_stop_names_the_rule_that_failed(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("nestedbase",
                Both + "fn main() {\n    let n = 5\n    let a: SmallQty = n\n    print(\"{a}\")\n    let z = n - 5\n    let b: SmallQty = @z\n    print(\"never {b}\")\n}\n",
                "5\n",
                DoesNotFit("Quantity", Rule)),
            ("nestedown",
                Both + "fn main() {\n    let n = 5\n    let q: Quantity = n\n    let a: SmallQty = q\n    print(\"{a}\")\n    let big = n * 4\n    let b: Quantity = big\n    let c: SmallQty = @b\n    print(\"never {c}\")\n}\n",
                "5\n",
                DoesNotFit("SmallQty", "value <= 10")),
        ];

        foreach (var row in cases)
        {
            await StopsAsync(row.Name, row.Source, row.Output, row.Stop, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Invalid_range_rules_and_cycles_are_refused(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("missing rule", A_range_type_without_a_rule_is_refused_for_good),
            ("base cycles", Range_types_over_each_other_in_a_circle_are_refused),
            ("rule cycles", A_rule_that_needs_its_own_type_loops_and_is_refused),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_range_type_without_a_rule_is_refused_for_good(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = OnlyError("type Count = Int\n\nfn main() {\n    let c: Count = 3\n    print(\"{c}\")\n}\n", DiagnosticCodes.RangeTypeWithoutRule);
        Check.Equal("Count", Underlined(error), "underlined");
        Check.True(!error.Message.Contains("not yet", StringComparison.OrdinalIgnoreCase), "no 'not yet' wording: " + error.Message);
        Check.Equal("Count", Underlined(OnlyError("type Count = Int\n\nfn main() {\n    let c = Count(3)\n    print(\"{c}\")\n}\n", DiagnosticCodes.RangeTypeWithoutRule)), "used as a function");
    }

    private static async Task Range_types_over_each_other_in_a_circle_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic[] errors = [.. CheckerKit.CheckText("type Small = Big where value <= 10\ntype Big = Small where value >= 1\n\nfn main() {\n    print(\"x\")\n}\n").AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.Equal("AGNI3007", string.Join(",", errors.Select(d => d.Code)), "one report for the circle");
        Check.Contains("Small -> Big -> Small", errors[0].Message);
        Diagnostic itself = OnlyError("type Loop = Loop where value > 0\n", DiagnosticCodes.RangeTypesDependOnEachOther);
        Check.Contains("Loop -> Loop", itself.Message);
    }

    private static async Task A_rule_that_needs_its_own_type_loops_and_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic direct = OnlyError("type Quantity = Int where positive(value)\n\nfn positive(q: Quantity) -> Bool {\n    return q > 0\n}\n\nfn main() {\n    print(\"x\")\n}\n", DiagnosticCodes.RangeRuleLoops);
        Check.Equal("Quantity", Underlined(direct), "underlined");
        Diagnostic through = OnlyError("type Quantity = Int where outer(value)\n\nfn outer(n: Int) -> Bool {\n    return inner(n)\n}\n\nfn inner(n: Int) -> Bool {\n    let q: Quantity = n\n    return q > 0\n}\n\nfn main() {\n    print(\"x\")\n}\n", DiagnosticCodes.RangeRuleLoops);
        Check.Contains("Quantity -> 'outer' -> 'inner' -> Quantity", through.Message);
        OnlyError("type Quantity = Int where converts(value)\n\nfn converts(n: Int) -> Bool {\n    let answer = Quantity.from(n)\n    return true\n}\n\nfn main() {\n    print(\"x\")\n}\n", DiagnosticCodes.RangeRuleLoops);
        NoErrors("fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\ntype Quantity = Int where positive(value)\n\nfn main() {\n    print(\"x\")\n}\n");
    }

    private static Diagnostic OnlyError(string text, DiagnosticCodeInfo code) => RangeKit.OnlyError(text, code);
}
