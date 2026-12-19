using System.Globalization;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.TestRunner;
using Agni.Tests.Tested;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class Review14FoundTests
{
    private const string Small = "type Small = Int where value >= 1 and value <= 9\n\n";

    [Test(FullGate = true)]
    private static Task Range_rules_refuse_operations_that_could_stop_or_run_too_long(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("float rounding", A_rule_that_rounds_a_float_is_refused),
                ("indexing and slicing", A_rule_that_indexes_or_slices_a_list_is_refused),
                ("unwrap", A_rule_that_unwraps_is_refused),
                ("quantifiers", Review14MoreTests.A_rule_with_its_own_forall_or_exists_is_refused),
                ("unbounded shift", Review9FoundTests.Unbounded_shift_in_rule_is_rejected),
            ], cancellationToken);

    private static async Task A_rule_that_rounds_a_float_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Whole = Float where value.round() > 0\n\nfn main() {\n    print(\"{Whole.from(1.0e30)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
        OnlyError("type Big = Int where value.to_float().round() > 0\n\nfn main() {\n    print(\"{Big.from(9223372036854775807)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
    }

    private static async Task A_rule_that_indexes_or_slices_a_list_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Pick = Int where value >= 0 and [1, 2, 3][value] > 0\n\nfn main() {\n    print(\"{Pick.from(7)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
        OnlyError("type Cut = Int where [1, 2, 3][1..value].length > 0\n\nfn main() {\n    print(\"{Cut.from(7)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
    }

    private static async Task A_rule_that_unwraps_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Found = Int where [1, 2, 3].get(value).unwrap() > 0\n\nfn main() {\n    print(\"{Found.from(7)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
    }

    [Test(FullGate = true)]
    private static Task Generated_inputs_and_approval_examples_follow_range_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("generated collections", Generated_tests_give_list_and_map_items_only_values_that_keep_their_rule),
                ("approval examples", Approval_examples_give_list_items_only_values_that_keep_their_rule),
                ("generated parameters", Review7FoundTests.Generated_tests_give_a_range_parameter_only_values_that_keep_its_rule),
            ], cancellationToken);

    private static async Task Generated_tests_give_list_and_map_items_only_values_that_keep_their_rule(CancellationToken cancellationToken)
    {
        const string source = Small
            + "fn count_bad(xs: List<Small>) -> Int\n    ensures result == 0\n{\n    var bad = 0\n    for x in xs {\n        if x < 1 or x > 9 {\n            bad += 1\n        }\n    }\n    return bad\n}\n\n"
            + "fn map_bad(m: Map<Text, Small>) -> Int\n    ensures result == 0\n{\n    var bad = 0\n    for (k, v) in m {\n        if v < 1 or v > 9 {\n            bad += 1\n        }\n    }\n    return bad\n}\n\n"
            + "fn nested_bad(xs: List<List<Small>>) -> Int\n    ensures result == 0\n{\n    var bad = 0\n    for ys in xs {\n        for y in ys {\n            if y < 1 or y > 9 {\n                bad += 1\n            }\n        }\n    }\n    return bad\n}\n";
        GeneratedReport report = await GeneratedKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedKit.Survives(report, "count_bad");
        GeneratedKit.Survives(report, "map_bad");
        GeneratedKit.Survives(report, "nested_bad");
    }

    private static async Task Approval_examples_give_list_items_only_values_that_keep_their_rule(CancellationToken cancellationToken)
    {
        const string source = Small + "fn total(xs: List<Small>) -> Int\n    ensures result >= 0\n{\n    var t = 0\n    for x in xs {\n        t += x\n    }\n    return t\n}\n";
        ExampleFunction total = Examples.ExamplesKit.Only(await Examples.ExamplesKit.ExamplesAsync(source, cancellationToken).ConfigureAwait(false), "total");
        Check.True(total.Cases.Count > 0, "total has examples: " + total.Reason);
        foreach (ExampleCase example in total.Cases)
        {
            string text = example.Inputs[0].Text.Trim('[', ']');
            long[] items = text.Length == 0 ? [] : [.. text.Split(", ").Select(t => long.Parse(t, CultureInfo.InvariantCulture))];
            Check.True(items.All(static q => q >= 1 && q <= 9), example.Id + " shows xs = " + example.Inputs[0].Text + ", which a List<Small> can never hold");
        }
    }

    [Test(FullGate = true)]
    private static Task Branches_and_matches_infer_the_required_plain_type(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("if branch", An_if_whose_first_branch_is_a_range_value_gives_the_plain_type_that_is_wanted),
                ("match arm", A_match_whose_first_arm_is_a_range_value_gives_the_plain_type_that_is_wanted),
                ("written zero", A_written_zero_in_a_match_arm_of_an_int_function_is_not_checked_against_the_range_type),
                ("mixed branches and arms", Review14MoreTests.If_and_match_mixing_a_range_value_and_a_plain_number_give_the_plain_type),
            ], cancellationToken);

    private static Task An_if_whose_first_branch_is_a_range_value_gives_the_plain_type_that_is_wanted(CancellationToken cancellationToken) =>
        RunsAsync(
            "r14if",
            Small + "fn pick(s: Small, n: Int, c: Bool) -> Int {\n    return if c { s } else { n }\n}\n\n"
                + "fn main() {\n    let s: Small = 3\n    let n = 0\n    let x: Int = if n > 1 { s } else { n }\n    print(\"{x} {pick(s, 0, false)}\")\n}\n",
            "0 0\n",
            cancellationToken);

    private static Task A_match_whose_first_arm_is_a_range_value_gives_the_plain_type_that_is_wanted(CancellationToken cancellationToken) =>
        RunsAsync(
            "r14match",
            Small + "fn opt(o: Small?, n: Int) -> Int {\n    return match o {\n        Some(v) => v\n        None => n\n    }\n}\n\n"
                + "fn main() {\n    print(\"{opt(None, 0)}\")\n}\n",
            "0\n",
            cancellationToken);

    private static async Task A_written_zero_in_a_match_arm_of_an_int_function_is_not_checked_against_the_range_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Small + "fn opt(o: Small?) -> Int {\n    return match o {\n        Some(v) => v\n        None => 0\n    }\n}\n\nfn main() {\n    print(\"{opt(None)}\")\n}\n");
    }

    [Test(FullGate = true)]
    private static Task Arithmetic_bounds_and_guards_control_rule_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("guarded divisor", A_divisor_bounded_by_earlier_guards_is_accepted),
                ("suggested guard", The_guard_the_refusal_suggests_makes_the_rule_accepted),
                ("operation-specific messages", Review14MoreTests.A_rule_that_could_stop_says_what_goes_wrong_and_what_to_write_instead),
                ("multiple stop risks", Review14MoreTests.A_rule_that_could_stop_in_several_ways_gets_one_error_listing_each),
                ("sum and product bounds", Review14MoreTests.Bounds_of_sums_and_products_are_worked_out_but_a_possible_zero_is_still_refused),
                ("remainder by negative one", Review9FoundTests.Remainder_by_negative_one_is_safe),
            ], cancellationToken);

    private static async Task A_divisor_bounded_by_earlier_guards_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Near = Int where value >= -100 and value <= 100 and 1000 / (value + 200) > 0\n\nfn main() {\n    print(\"{Near.from(0)}\")\n}\n");
        NoErrors("type Digit = Byte where value.to_int() * 2 <= 18\n\nfn main() {\n    let d: Digit = 9\n    print(\"{d}\")\n}\n");
    }

    private static async Task The_guard_the_refusal_suggests_makes_the_rule_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Past = Int where value >= 0 and value <= 100 and (value - 5) != 0 and 100 / (value - 5) > 1\n\nfn main() {\n    print(\"{Past.from(5)}\")\n}\n");
    }
}
