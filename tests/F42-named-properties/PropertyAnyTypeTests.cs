using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyAnyTypeTests
{
    private const string ExpectedAnswers =
        "true false false\ntrue false\ntrue false\ntrue false\ntrue true false\ntrue false true true\ntrue false true false true\n";

    private const string Line = "record Line {\n    name: Text\n    qty: Int\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Items_of_any_type_give_the_right_answers_when_interpreted(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(await PropertyKit.SampleAsync("any-type", cancellationToken).ConfigureAwait(false), cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    [Test]
    private static async Task Items_of_any_type_give_the_right_answers_when_compiled(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f42-any-type");
        await kit.WriteAsync("checks.agni", await PropertyKit.SampleAsync("any-type", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "checks.agni").ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    [Test]
    private static async Task A_broken_text_promise_stops_the_program(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn drop(values: List<Text>) -> List<Text>\n    ensures same_items(result, values)\n{\n    return values[1..values.length]\n}\n\nfn main() {\n    print(\"{drop([\"a\", \"b\"])}\")\n}\n",
            cancellationToken,
            path: "f42.agni").ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: drop broke its promise ensures same_items(result, values) at f42.agni:4:5");
    }

    [Test(Smoke = true)]
    private static async Task A_sort_of_bytes_is_proved_like_the_whole_number_sort(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await PropertyKit.SampleAsync("byte-sort", cancellationToken).ConfigureAwait(false), cancellationToken);
        IsProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        EverythingProved(report);
    }

    [Test]
    private static async Task A_sort_of_a_range_type_is_proved(CancellationToken cancellationToken)
    {
        string sample = await PropertyKit.SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false);
        string scores = "type Score = Int where value >= 0 and value <= 100\n\n"
            + sample[..sample.IndexOf("fn main", StringComparison.Ordinal)].Replace("List<Int>", "List<Score>", StringComparison.Ordinal);
        VerificationReport report = Verify(scores, cancellationToken);
        IsProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        EverythingProved(report);
    }

    [Test]
    private static async Task Giving_back_a_list_of_records_or_texts_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Line + "fn keep_lines(values: List<Line>) -> List<Line>\n    ensures same_items(result, values)\n{\n    return values\n}\n\n"
            + "fn keep_names(values: List<Text>) -> List<Text>\n    ensures same_items(values, result)\n{\n    return values\n}\n",
            cancellationToken);
        IsProved(report, "keep_lines", "ensures same_items(result, values)");
        IsProved(report, "keep_names", "ensures same_items(values, result)");
    }

    [Test]
    private static async Task A_sorted_list_of_decimals_passed_on_stays_sorted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn keep(values: List<Float>) -> List<Float>\n    requires is_sorted(values)\n    ensures is_sorted(result)\n{\n    return values\n}\n\n"
            + "fn main() {\n    print(\"{keep([2.5])}\")\n}\n",
            cancellationToken);
        IsProved(report, "keep", "ensures is_sorted(result)");
        IsProved(report, "keep", "requires is_sorted(values)");
    }

    [Test]
    private static async Task An_unfollowed_item_type_is_never_proved_for_a_wrong_promise(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn other(values: List<Float>, others: List<Float>) -> List<Float>\n    requires is_sorted(values)\n    ensures is_sorted(result)\n{\n    return others\n}\n\n"
            + "fn low(values: List<Float>) -> Float\n    requires is_sorted(values) and values.length > 0\n{\n    return values[0]\n}\n\n"
            + "fn main() {\n    print(\"{low([3.0, 1.0])}\")\n}\n",
            cancellationToken);
        NotProved(report, "other", "ensures is_sorted(result)");
        NotProved(report, "low", "requires is_sorted(values) and values.length > 0");
    }

    [Test]
    private static async Task Swapping_two_texts_is_not_sure_and_says_why(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn swap(values: List<Text>, a: Int, b: Int) -> List<Text>\n    requires 0 <= a and a < values.length and 0 <= b and b < values.length\n    ensures same_items(result, values)\n{\n"
            + "    var xs = values\n    let t = xs[a]\n    mut xs.set(a, xs[b])\n    mut xs.set(b, t)\n    return xs\n}\n",
            cancellationToken);
        PromiseVerdict verdict = ProvedKit.Promise(report, "swap", "ensures same_items(result, values)");
        Check.True(!verdict.Proved && !verdict.IsBroken, "not sure");
        Check.Contains(Limits.OtherItems, verdict.Reason);
    }

    [Test]
    private static async Task Each_not_sure_reason_names_its_own_item_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Line + "fn lines(values: List<Line>, others: List<Line>) -> List<Line>\n    ensures same_items(result, values)\n{\n    return others\n}\n\n"
            + "fn prices(values: List<Float>, others: List<Float>) -> List<Float>\n    ensures same_items(result, values)\n{\n    return others\n}\n",
            cancellationToken);
        Check.Contains(Limits.RecordItems, ProvedKit.Promise(report, "lines", "ensures same_items(result, values)").Reason);
        Check.Contains(Limits.OtherItems, ProvedKit.Promise(report, "prices", "ensures same_items(result, values)").Reason);
    }

    [Test(Smoke = true)]
    private static async Task A_lost_text_or_record_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("any-type-broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "lose_name", "ensures same_items(result, values)");
        IsBroken(report, "lose_line", "ensures same_items(result, values)");
    }

    [Test]
    private static async Task An_added_true_or_false_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("any-type-broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "add_flag", "ensures same_items(result, values)");
    }

    [Test]
    private static async Task Misordered_decimals_and_bytes_are_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("any-type-broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "keep_prices", "ensures is_sorted(result)");
        IsBroken(report, "misorder_bytes", "ensures is_sorted(result) and same_items(result, [a, b])");
        Check.Contains("a = 1, b = 0", ProvedKit.Promise(report, "misorder_bytes", "ensures is_sorted(result) and same_items(result, [a, b])").Counterexample!.Shown);
    }

    [Test]
    private static async Task Another_list_of_texts_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("any-type-broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "other_names", "ensures same_items(values, result)");
    }

    [Test(Smoke = true)]
    private static async Task Is_sorted_refuses_items_without_an_order_and_names_the_allowed_types(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string item in new[] { "Bool", "Line", "Int?" })
        {
            Diagnostic error = RejectedWith(Line + $"fn f(values: List<{item}>) -> Bool {{\n    return is_sorted(values)\n}}\n", DiagnosticCodes.TypeMismatch);
            Check.Equal("values", Underlined(error), "underlined for " + item);
            Check.Contains("Int, Byte, Float or Text (texts by character code, as compare_text orders them), or a range type of one of these", error.Message);
            Check.Contains($"List<{item}>", error.Message);
        }
    }

    [Test]
    private static async Task Items_of_a_type_parameter_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic order = RejectedWith("fn f<T>(values: List<T>) -> Bool {\n    return is_sorted(values)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("'T' is a type parameter", order.Message);
        Diagnostic same = RejectedWith("fn f<T>(a: List<T>, b: List<T>) -> Bool {\n    return same_items(a, b)\n}\n", DiagnosticCodes.NotYetSupported);
        Check.Contains("comparing values of a type parameter is not decided yet", same.Message);
    }

    [Test]
    private static async Task Same_items_refuses_lists_of_different_item_types_and_non_lists(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic mixed = RejectedWith("fn f(a: List<Int>, b: List<Text>) -> Bool {\n    return same_items(a, b)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("b", Underlined(mixed), "underlined");
        Diagnostic single = RejectedWith("fn f(a: Int) -> Bool {\n    return is_sorted(a)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("'is_sorted' takes a list", single.Message);
    }

    [Test]
    private static async Task A_written_list_takes_its_item_type_from_the_other_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn f(bytes: List<Byte>, names: List<Text>) -> Bool {\n    return same_items([1, 2], bytes) and same_items([], names) and is_sorted([]) and same_items([], [])\n}\n");
        Check.Equal(0, file.AllDiagnostics.Count(static d => d.Severity == Severity.Error), "no errors");
    }
}
