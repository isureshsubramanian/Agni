using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class Review14MoreTests
{
    private const string Small = "type Small = Int where value >= 1 and value <= 9\n\n";

    internal static async Task A_rule_with_its_own_forall_or_exists_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic all = OnlyError("type Up = Int where value >= 0 and forall i in 0..value: i >= 0\n\nfn main() {\n    print(\"{Up.from(9223372036854775807)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("forall or exists", all.Message);
        OnlyError("type HasThree = Int where exists i in 0..value: i == 3\n", DiagnosticCodes.RangeRuleMayStop);
    }

    internal static async Task A_rule_that_could_stop_says_what_goes_wrong_and_what_to_write_instead(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic loop = OnlyError("type Wide = Int where value >= 0 and forall i in 0..value: i >= 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Equal("This operation in the rule of Wide could run for a very long time in a forall or exists, which a rule cannot use; write the rule without forall or exists.", loop.Message);
        Diagnostic unwrap = OnlyError("type Some9 = Int where Some(value).unwrap() > 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Equal("This operation in the rule of Some9 could find no value in .unwrap() and stop the program; handle the absent value instead of calling .unwrap().", unwrap.Message);
        Check.True(!loop.Message.Contains("and stop the program.", StringComparison.Ordinal), "a rule that cannot finish is not said to stop:\n" + loop.Message);
    }

    internal static async Task A_rule_that_could_stop_in_several_ways_gets_one_error_listing_each(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic both = OnlyError("type Odd = Int where value != 5 and 100 / (5 - value) > 1\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("2 places", both.Message);
        Check.Contains("Add an earlier guard", both.Message);
        Diagnostic mixed = OnlyError("type Mixed = Int where value * value > 0 and [1, 2][value] > 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("overflow or divide by zero", mixed.Message);
        Check.Contains("indexing", mixed.Message);
    }

    internal static async Task Bounds_of_sums_and_products_are_worked_out_but_a_possible_zero_is_still_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Mid = Int where value >= 0 and value <= 10 and 1000 / ((value * 3 + 1) * 1000) >= 0\n");
        NoErrors("type Low = Byte where value <= 9 and 100 / (value.to_int() + 1) > 0\n");
        OnlyError("type Zero = Int where value >= 0 and value <= 10 and 100 / (value - 5) > 0\n", DiagnosticCodes.RangeRuleMayStop);
        OnlyError("type Wide = Int where value >= 0 and 1000 / (value + 1) > 0\n", DiagnosticCodes.RangeRuleMayStop);
        OnlyError("type Other = Int where value >= 0 and value <= 100 and (value - 4) != 0 and 100 / (value - 5) > 1\n", DiagnosticCodes.RangeRuleMayStop);
    }

    [Test(FullGate = true)]
    private static Task Mixed_values_keep_range_types_only_where_required(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("collections with plain values", Lists_and_maps_mixing_a_range_value_and_a_plain_number_hold_the_plain_type),
                ("reassigned variable", A_var_that_starts_as_a_range_value_and_is_given_a_plain_number_holds_the_plain_type),
                ("range values alone", A_range_value_alone_keeps_its_range_type),
                ("written collection type", A_written_range_type_keeps_the_rule_for_a_mixed_list),
            ], cancellationToken);

    private static Task Lists_and_maps_mixing_a_range_value_and_a_plain_number_hold_the_plain_type(CancellationToken cancellationToken) =>
        RunsAsync(
            "r14mix",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    let xs = [s, n]\n    let m = [\"a\": s, \"b\": n]\n    let ys = [n, s]\n"
                + "    print(\"{xs[1]} {m.get(\"b\")} {ys[0]}\")\n}\n",
            "0 Some(0) 0\n",
            cancellationToken);

    internal static Task If_and_match_mixing_a_range_value_and_a_plain_number_give_the_plain_type(CancellationToken cancellationToken) =>
        RunsAsync(
            "r14mixif",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    let o: Small? = None\n    let x = if n > 1 { s } else { n }\n"
                + "    let y = match o {\n        Some(v) => v\n        None => n\n    }\n    print(\"{x} {y}\")\n}\n",
            "0 0\n",
            cancellationToken);

    private static Task A_var_that_starts_as_a_range_value_and_is_given_a_plain_number_holds_the_plain_type(CancellationToken cancellationToken) =>
        RunsAsync(
            "r14mixvar",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    var x = s\n    x = n\n    var y = s\n    y += 100\n    print(\"{x} {y}\")\n}\n",
            "0 103\n",
            cancellationToken);

    private static async Task A_range_value_alone_keeps_its_range_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Small + "fn want(xs: List<Small>) -> Int {\n    return xs.length\n}\n\n"
            + "fn main() {\n    let s: Small = 3\n    let t: Small = 4\n    let x = s\n    var y = s\n    y = t\n    print(\"{want([x, y, s])}\")\n}\n");
    }

    private static Task A_written_range_type_keeps_the_rule_for_a_mixed_list(CancellationToken cancellationToken) =>
        StopsAsync(
            "r14mixwritten",
            Small + "fn main() {\n    let s: Small = 3\n    let n = 0\n    print(\"{s}\")\n    let xs: List<Small> = [s, @n]\n    print(\"never {xs}\")\n}\n",
            "3\n",
            DoesNotFit("Small", "value >= 1 and value <= 9"),
            cancellationToken);
}
