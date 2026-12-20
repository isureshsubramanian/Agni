using System.Text.Json;
using Agni.Fallbacks;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Contracts;

internal static class Review12NearbyTests
{
    private const string Positive = "type Positive = Int where value >= 1\n";

    private const string Identity = "fn f(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n";

    private static async Task NeverBrokenAsync(string source, CancellationToken cancellationToken)
    {
        GeneratedReport report = await GeneratedTests.RunAsync(CoreKit.Lower(source), new GeneratedTestOptions(), null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, report.Broken, "generated inputs keep the range rules; " + report.Functions[0].Message);
        Check.Equal(1, report.Tested, "valid range inputs are tested");
    }

    [Test(FullGate = true)]
    private static Task Generated_inputs_preserve_nested_range_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("list elements", Review12FoundTests.Generated_inputs_preserve_list_element_range_rules),
                ("map values", Generated_map_values_keep_their_range_rules),
                ("record fields", Generated_record_fields_holding_range_lists_keep_their_rules),
                ("nested lists", Generated_nested_lists_keep_the_rule_of_the_innermost_items),
            ], cancellationToken);

    private static Task Generated_map_values_keep_their_range_rules(CancellationToken cancellationToken) =>
        NeverBrokenAsync(Positive + "fn f(m: Map<Int, Positive>, k: Int) -> Int\n    ensures result >= 1\n{\n    return match m.get(k) {\n        Some(x) => x\n        None => 1\n    }\n}\n", cancellationToken);

    private static Task Generated_record_fields_holding_range_lists_keep_their_rules(CancellationToken cancellationToken) =>
        NeverBrokenAsync(Positive + "record Bag {\n    xs: List<Positive>\n}\n\nfn f(b: Bag) -> Bool\n    ensures forall x in b.xs: x >= 1\n{\n    return true\n}\n", cancellationToken);

    private static Task Generated_nested_lists_keep_the_rule_of_the_innermost_items(CancellationToken cancellationToken) =>
        NeverBrokenAsync(Positive + "fn f(xs: List<List<Positive>>) -> Bool\n    ensures forall row in xs: forall x in row: x >= 1\n{\n    return true\n}\n", cancellationToken);

    internal static async Task A_test_with_the_same_body_still_counts_as_saved(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-saved");
        string path = await kit.WriteAsync("a.agni", "fn f() -> Int\n    ensures result == 1\n{\n    return 0\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult first = await kit.AgniAsync(cancellationToken, "test", "a.agni", "--generated", "--json").ConfigureAwait(false);
        Check.Equal(1, first.ExitCode, "the broken promise is found");
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult second = await kit.AgniAsync(cancellationToken, "test", "a.agni", "--generated", "--json").ConfigureAwait(false);
        Check.Contains("already-saved", second.Output);
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Equal(saved, after, "a second run does not save the same test again");
        Check.Equal(1, CoreKit.Lower(after).Tests.Count, "one saved test");
    }

    internal static async Task An_approved_example_in_a_CRLF_file_keeps_CRLF_line_endings(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-crlf-kept");
        string path = await kit.WriteAsync("a.agni", Identity.ReplaceLineEndings("\r\n"), cancellationToken).ConfigureAwait(false);
        ProcessResult offered = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--examples", "--json").ConfigureAwait(false);
        Check.Equal(0, offered.ExitCode, "examples offered: " + offered.Error);
        using JsonDocument examples = JsonDocument.Parse(offered.Output);
        string id = examples.RootElement.GetProperty("functions")[0].GetProperty("cases")[0].GetProperty("id").GetString()!;
        ProcessResult answer = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--answer", id + "=yes", "--json").ConfigureAwait(false);
        Check.Equal(0, answer.ExitCode, "answer: " + answer.Output + answer.Error);
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(after.Contains("test \"", StringComparison.Ordinal), "the approval is saved as a test");
        Check.True(!after.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n', StringComparison.Ordinal), "every line still ends with CRLF");
    }

    internal static async Task An_outdated_example_id_without_json_still_explains_on_the_error_stream(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review12-text");
        await kit.WriteAsync("a.agni", Identity, cancellationToken).ConfigureAwait(false);
        ProcessResult offered = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--examples", "--json").ConfigureAwait(false);
        using JsonDocument examples = JsonDocument.Parse(offered.Output);
        string id = examples.RootElement.GetProperty("functions")[0].GetProperty("cases")[0].GetProperty("id").GetString()!;
        ProcessResult answer = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--answer", id[..id.LastIndexOf('-')] + "=yes").ConfigureAwait(false);
        Check.Equal(2, answer.ExitCode, "the incomplete id is a usage error");
        Check.Contains("missing its four-character fingerprint", answer.Error);
    }
}
