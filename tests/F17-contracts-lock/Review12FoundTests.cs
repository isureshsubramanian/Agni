using System.Text.Json;
using Agni.Fallbacks;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class Review12FoundTests
{
    private const string Identity = "fn f(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n";

    internal static async Task Generated_inputs_preserve_list_element_range_rules(CancellationToken cancellationToken)
    {
        const string source = "type Positive = Int where value >= 1\nfn f(xs: List<Positive>) -> Bool\n    ensures forall x in xs: x >= 1\n{\n    return true\n}\n";
        GeneratedReport report = await GeneratedTests.RunAsync(CoreKit.Lower(source), new GeneratedTestOptions(), null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, report.Broken, "a List<Positive> cannot contain zero; " + report.Functions[0].Message);
        Check.Equal(1, report.Tested, "valid range inputs are tested");
    }

    [Test(FullGate = true)]
    private static Task Plain_readings_preserve_expression_grouping(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("equivalences", Equivalence_grouping_remains_visible_in_plain_readings),
                ("range disjunctions", Review24FoundTests.A_range_chain_groups_each_disjunction_before_joining_the_rules),
                ("named properties", Review24FoundTests.Equality_to_a_named_property_reads_as_boolean_equivalence),
                ("negation", Review6FoundTests.Not_before_and_reads_differently_from_not_of_the_whole_and),
                ("or inside and", Review6FoundTests.Brackets_around_or_inside_and_are_kept_in_the_reading),
                ("implication inside and", Review6FoundTests.An_implication_joined_with_and_does_not_read_as_if_then_both),
                ("old expressions", Review6FoundTests.Old_of_a_sum_reads_differently_from_a_sum_with_old_on_one_side),
            ], cancellationToken);

    private static async Task Equivalence_grouping_remains_visible_in_plain_readings(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string first = "(a == (b == c)) and d";
        const string second = "a == (b == c and d)";
        static string Program(string promise) => "fn f(a: Bool, b: Bool, c: Bool, d: Bool) -> Bool\n    ensures " + promise + "\n{\n    return true\n}\n";
        string left = Program(first);
        string right = Program(second);
        Check.True(!CoreKit.Checked(left).HasErrors && !CoreKit.Checked(right).HasErrors, "both programs typecheck");
        Check.True(!string.Equals(Sheet(left).Functions[0].Reading, Sheet(right).Functions[0].Reading, StringComparison.Ordinal),
            "different promises must read differently: " + Sheet(left).Functions[0].Reading);
    }

    [Test(FullGate = true)]
    private static Task Saved_generated_tests_are_recognized_by_kind_and_body(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("function body", A_function_body_does_not_count_as_a_saved_generated_test),
                ("test body", Review12NearbyTests.A_test_with_the_same_body_still_counts_as_saved),
            ], cancellationToken);

    private static async Task A_function_body_does_not_count_as_a_saved_generated_test(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-body");
        await kit.WriteAsync("a.agni", "fn f() -> Int\n    ensures result == 1\n{\n    return 0\n}\nfn unused() {\n    let _ = f()\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "a.agni", "--generated", "--json").ConfigureAwait(false);
        Check.Equal(1, generated.ExitCode, "the broken promise is found");
        ProcessResult replay = await kit.AgniAsync(cancellationToken, "test", "a.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, replay.ExitCode, "the generated failure must be saved and repeat; " + generated.Output + replay.Output);
    }

    [Test(FullGate = true)]
    private static Task Approved_examples_preserve_crlf(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("avoid duplicates", An_approved_example_is_not_duplicated_after_CRLF_conversion),
                ("preserve line endings", Review12NearbyTests.An_approved_example_in_a_CRLF_file_keeps_CRLF_line_endings),
            ], cancellationToken);

    private static async Task An_approved_example_is_not_duplicated_after_CRLF_conversion(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-crlf");
        string path = await kit.WriteAsync("a.agni", Identity, cancellationToken).ConfigureAwait(false);
        ProcessResult offered = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--examples", "--json").ConfigureAwait(false);
        Check.Equal(0, offered.ExitCode, "examples offered: " + offered.Error);
        using JsonDocument examples = JsonDocument.Parse(offered.Output);
        string id = examples.RootElement.GetProperty("functions")[0].GetProperty("cases")[0].GetProperty("id").GetString()!;
        ProcessResult first = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--answer", id + "=yes", "--json").ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, "first answer: " + first.Output + first.Error);
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, saved.ReplaceLineEndings("\r\n"), cancellationToken).ConfigureAwait(false);
        ProcessResult second = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--answer", id + "=yes", "--json").ConfigureAwait(false);
        Check.Equal(0, second.ExitCode, "second answer: " + second.Output + second.Error);
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, CoreKit.Lower(after).Tests.Count, "one approval should remain one ordinary test across line endings");
    }

    [Test(FullGate = true)]
    private static Task Outdated_example_ids_are_reported(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("JSON", An_outdated_example_id_still_returns_JSON),
                ("error stream", Review12NearbyTests.An_outdated_example_id_without_json_still_explains_on_the_error_stream),
            ], cancellationToken);

    private static async Task An_outdated_example_id_still_returns_JSON(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-json");
        await kit.WriteAsync("a.agni", Identity, cancellationToken).ConfigureAwait(false);
        ProcessResult offered = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--examples", "--json").ConfigureAwait(false);
        Check.Equal(0, offered.ExitCode, "examples offered");
        using JsonDocument examples = JsonDocument.Parse(offered.Output);
        string id = examples.RootElement.GetProperty("functions")[0].GetProperty("cases")[0].GetProperty("id").GetString()!;
        string incomplete = id[..id.LastIndexOf('-')];
        ProcessResult answer = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--answer", incomplete + "=yes", "--json").ConfigureAwait(false);
        Check.Equal(2, answer.ExitCode, "the incomplete id is a usage error");
        Check.True(answer.Output.TrimStart().StartsWith('{'), "--json must produce one machine-readable answer: " + answer.Error);
        using JsonDocument rejected = JsonDocument.Parse(answer.Output);
        Check.True(!rejected.RootElement.GetProperty("ok").GetBoolean(), "JSON describes the refusal");
    }
}
