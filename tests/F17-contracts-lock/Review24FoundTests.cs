using Agni.Diagnostics;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class Review24FoundTests
{
    private const string Range = "type Small = Int where value >= 0\n";
    private const string Helper = "fn positive(n: Int) -> Bool { return n >= 1 }\n";

    [Test(FullGate = true)]
    private static Task Helper_changes_are_reflected_in_contracts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("promise helper", Changing_a_helper_changes_the_promise_that_calls_it),
                ("range rule helper", Changing_a_helper_changes_the_reachable_range_rule_that_calls_it),
            ], cancellationToken);

    private static Task Changing_a_helper_changes_the_promise_that_calls_it(CancellationToken cancellationToken)
    {
        const string source = Helper + "fn f(n: Int)\n    requires positive(n)\n{}\n";
        return CheckRefusesAsync(source, source.Replace("n >= 1", "n >= 0", StringComparison.Ordinal),
            DiagnosticCodes.PromiseChangedSinceApproval, cancellationToken);
    }

    private static Task Changing_a_helper_changes_the_reachable_range_rule_that_calls_it(CancellationToken cancellationToken)
    {
        const string source = Helper + "type Small = Int where positive(value)\nfn f(n: Small) {}\n";
        return CheckRefusesAsync(source, source.Replace("n >= 1", "n >= 0", StringComparison.Ordinal),
            DiagnosticCodes.PromiseChangedSinceApproval, cancellationToken);
    }

    [Test(FullGate = true)]
    private static Task Range_removals_are_reported_even_when_the_range_is_still_used(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("wrapped field", Removing_a_range_from_a_wrapped_field_is_reported_even_if_the_range_is_still_used),
                ("parameter", Removing_a_range_from_a_parameter_is_reported_even_if_another_function_uses_it),
            ], cancellationToken);

    private static Task Removing_a_range_from_a_wrapped_field_is_reported_even_if_the_range_is_still_used(CancellationToken cancellationToken)
    {
        const string source = Range + "record Box {\n    items: List<Small>\n}\nfn f(box: Box) {}\nfn anchor(n: Small) {}\n";
        return CheckRefusesAsync(source, source.Replace("List<Small>", "List<Int>", StringComparison.Ordinal),
            DiagnosticCodes.PromiseRemovedSinceApproval, cancellationToken);
    }

    private static Task Removing_a_range_from_a_parameter_is_reported_even_if_another_function_uses_it(CancellationToken cancellationToken)
    {
        const string source = Range + "fn f(n: Small?) {}\nfn anchor(n: Small) {}\n";
        return CheckRefusesAsync(source, source.Replace("n: Small?", "n: Int?", StringComparison.Ordinal),
            DiagnosticCodes.PromiseRemovedSinceApproval, cancellationToken);
    }

    [Test(FullGate = true)]
    private static Task A_member_promise_is_reviewed_when_its_field_call_changes_from_item_to_key_lookup(CancellationToken cancellationToken)
    {
        const string source = "record Box {\n    items: List<Int>\n    fn f(n: Int)\n        requires items.contains(n)\n    {}\n}\n";
        return CheckRefusesAsync(source, source.Replace("List<Int>", "Map<Int, Int>", StringComparison.Ordinal),
            DiagnosticCodes.PromiseChangedSinceApproval, cancellationToken);
    }

    [Test(FullGate = true)]
    private static Task Contract_lock_distinguishes_meaningful_changes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("division before guard", Moving_a_division_before_its_requires_guard_needs_approval),
                ("integer digit separator", Adding_a_digit_separator_preserves_the_approved_integer),
            ], cancellationToken);

    private static Task Moving_a_division_before_its_requires_guard_needs_approval(CancellationToken cancellationToken)
    {
        const string before = "fn f(n: Int)\n    requires n != 0\n    requires 1 / n == 1\n{}\n";
        const string after = "fn f(n: Int)\n    requires 1 / n == 1\n    requires n != 0\n{}\n";
        return CheckRefusesAsync(before, after, DiagnosticCodes.PromiseChangedSinceApproval, cancellationToken);
    }

    private static async Task Adding_a_digit_separator_preserves_the_approved_integer(CancellationToken cancellationToken)
    {
        const string source = "fn f(n: Int)\n    requires n >= 1000\n{}\n";
        ProcessResult check = await CheckChangeAsync(source, source.Replace("1000", "1_000", StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, check.ExitCode, check.Error);
    }

    internal static async Task A_range_chain_groups_each_disjunction_before_joining_the_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string source = "type Base = Int where value == 0 or value == 1\ntype Small = Base where value == 1 or value == 2\nfn f(n: Small) {}\n";
        Check.Equal("(Small is 0 or Small is 1) and (Small is 1 or Small is 2)",
            CheckedSheet(source).TypeFacts.Single().Reading, "only 1 meets both rules");
    }

    internal static async Task Equality_to_a_named_property_reads_as_boolean_equivalence(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string source = "fn f(xs: List<Int>) -> Bool\n    ensures result == is_sorted(xs)\n{ return true }\n";
        Check.Equal("the result is true exactly when xs is in order",
            CheckedSheet(source).Functions.Single().Promises.Single().Reading, "the result agrees with the property");
    }

    [Test(FullGate = true)]
    private static async Task A_custom_contains_method_keeps_its_call_syntax_in_the_reading(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string source = "record Box {\n    fn contains(n: Int) -> Bool { return n == 0 }\n}\n"
            + "fn f(box: Box, n: Int)\n    requires box.contains(n)\n{}\n";
        Check.Equal("box.contains(n)", CheckedSheet(source).Functions.Single(f => f.Name == "f").Promises.Single().Reading,
            "the custom method tests for zero and the record holds no items");
    }

    private static async Task CheckRefusesAsync(string before, string after, DiagnosticCodeInfo code, CancellationToken cancellationToken)
    {
        ProcessResult check = await CheckChangeAsync(before, after, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, check.ExitCode, "check must refuse the change with " + code.Code + ": " + check.Error);
        Check.Contains("error " + code.Code + ":", check.Error);
    }

    private static async Task<ProcessResult> CheckChangeAsync(string before, string after, CancellationToken cancellationToken)
    {
        const string main = "\nfn main() {}\n";
        using CliKit kit = CliKit.Open("f17-review24");
        await kit.WriteAsync("review.agni", before + main, cancellationToken).ConfigureAwait(false);
        ProcessResult original = await kit.AgniAsync(cancellationToken, "contracts", "review.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, original.ExitCode, "the original source checks: " + original.Output + original.Error);
        await kit.WriteAsync("review.baseline.json", original.Output, cancellationToken).ConfigureAwait(false);
        ProcessResult control = await kit.AgniAsync(cancellationToken, "check", "review.agni").ConfigureAwait(false);
        Check.Equal(0, control.ExitCode, "the original still matches its fixture baseline: " + control.Error);
        await kit.WriteAsync("review.agni", after + main, cancellationToken).ConfigureAwait(false);
        ProcessResult revised = await kit.AgniAsync(cancellationToken, "contracts", "review.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, revised.ExitCode, "the revised source checks without the lock: " + revised.Output + revised.Error);
        return await kit.AgniAsync(cancellationToken, "check", "review.agni").ConfigureAwait(false);
    }
}
