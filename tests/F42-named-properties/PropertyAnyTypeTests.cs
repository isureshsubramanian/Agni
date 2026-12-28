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
        "true false false\ntrue false\ntrue false\ntrue false\ntrue true false\ntrue false true true\nfalse false false true true true\ntrue false true\n";

    private const string Line = "record Line {\n    name: Text\n    qty: Int\n}\n\n";

    internal static async Task Items_of_any_type_give_the_right_answers_when_interpreted(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(await PropertyKit.SampleAsync("any-type", cancellationToken).ConfigureAwait(false), cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    internal static async Task A_broken_text_promise_stops_the_program(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn drop(values: List<Text>) -> List<Text>\n    ensures same_items(result, values)\n{\n    return values[1..values.length]\n}\n\nfn main() {\n    print(\"{drop([\"a\", \"b\"])}\")\n}\n",
            cancellationToken,
            path: "f42.agni").ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: drop broke its promise ensures same_items(result, values) at f42.agni:4:5");
    }

    internal static async Task Items_of_any_type_give_the_right_answers_when_compiled(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f42-any-type");
        await kit.WriteAsync("checks.agni", await PropertyKit.SampleAsync("any-type", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "checks.agni").ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(ExpectedAnswers, run.Output, "output");
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "checks.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, built.Error);
        byte[] program = await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "bin", "checks.dll"), cancellationToken).ConfigureAwait(false);
        Check.True(program.AsSpan().IndexOf("ContinueTyped"u8) < 0, "a built program cannot make calls by name, and these answers need none");
    }

    internal static async Task A_sort_of_bytes_is_proved_like_the_whole_number_sort(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await PropertyKit.SampleAsync("byte-sort", cancellationToken).ConfigureAwait(false), cancellationToken);
        IsProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        EverythingProved(report);
    }

    internal static async Task A_sort_of_a_range_type_is_proved(CancellationToken cancellationToken)
    {
        string sample = await PropertyKit.SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false);
        string scores = "type Score = Int where value >= 0 and value <= 100\n\n"
            + sample[..sample.IndexOf("fn main", StringComparison.Ordinal)].Replace("List<Int>", "List<Score>", StringComparison.Ordinal);
        VerificationReport report = Verify(scores, cancellationToken);
        IsProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        EverythingProved(report);
    }

    [Test]
    private static async Task Properties_of_unchanged_lists_are_proved(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("same records or texts", Giving_back_a_list_of_records_or_texts_keeps_the_same_items),
            ("sorted decimals", A_sorted_list_of_decimals_passed_on_stays_sorted),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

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

    [Test(Smoke = true)]
    private static async Task Proof_limits_for_other_item_types_are_reported(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("decimal order", An_unfollowed_item_type_is_never_proved_for_a_wrong_promise),
            ("text swaps", Swapping_two_texts_keeps_the_same_items_and_is_proved),
            ("reasons by type", Each_not_sure_reason_names_its_own_item_type),
            ("text sort", PropertyTextTests.A_sort_of_texts_stays_not_sure_and_is_never_proved),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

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

    private static async Task Swapping_two_texts_keeps_the_same_items_and_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn swap(values: List<Text>, a: Int, b: Int) -> List<Text>\n    requires 0 <= a and a < values.length and 0 <= b and b < values.length\n    ensures same_items(result, values)\n{\n"
            + "    var xs = values\n    let t = xs[a]\n    mut xs.set(a, xs[b])\n    mut xs.set(b, t)\n    return xs\n}\n",
            cancellationToken);
        IsProved(report, "swap", "ensures same_items(result, values)");
        ProvedKit.EveryProofPassesTheKernel(report);
    }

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
    private static async Task Property_calls_check_their_input_types(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("unordered types", Is_sorted_refuses_items_without_an_order_and_names_the_allowed_types),
            ("type parameters", Items_of_a_type_parameter_require_a_limit),
            ("keeper items", Same_items_refuses_keeper_items),
            ("incompatible types", Same_items_refuses_lists_of_different_item_types_and_non_lists),
            ("list type inferred", A_written_list_takes_its_item_type_from_the_other_list),
            ("ordering diagnostic", PropertyTextTests.Lists_without_an_order_are_still_refused),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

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

    private static async Task Items_of_a_type_parameter_require_a_limit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic order = RejectedWith("fn f<T>(values: List<T>) -> Bool {\n    return is_sorted(values)\n}\n", DiagnosticCodes.TypeParameterNeedsLimit);
        Check.Contains("'Ordered'", order.Message);
        Diagnostic same = RejectedWith("fn f<T>(a: List<T>, b: List<T>) -> Bool {\n    return same_items(a, b)\n}\n", DiagnosticCodes.TypeParameterNeedsLimit);
        Check.Contains("'Equal'", same.Message);
    }

    private static Task Same_items_refuses_keeper_items(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string item in new[] { "K", "List<K>", "K?" })
        {
            Diagnostic error = RejectedWith(
                $"keeper K {{ var n: Int }}\nfn f(a: List<{item}>, b: List<{item}>) -> Bool {{ return same_items(a, b) }}\n",
                DiagnosticCodes.KeeperComparedOrPrinted);
            Check.Equal("a", Underlined(error), item);
        }

        return Task.CompletedTask;
    }

    private static async Task Same_items_refuses_lists_of_different_item_types_and_non_lists(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string foreign = "foreign \"System.Text.StringBuilder\" {\n    type Builder\n    fn new() -> Builder\n}\n";
        foreach (string item in new[] { "Builder", "Builder?" })
        {
            Diagnostic[] diagnostics = [.. CheckText(foreign + $"fn f(xs: List<{item}>) -> Bool {{ return same_items(xs, xs) }}\n").AllDiagnostics];
            Check.Equal(2, diagnostics.Length, DiagnosticText.Format(diagnostics));
            Check.Equal(DiagnosticCodes.ForeignNotCompared.Code, diagnostics.Single(d => d.Severity == Severity.Warning).Code,
                DiagnosticText.Format(diagnostics));
            Diagnostic opaque = diagnostics.Single(d => d.Severity == Severity.Error);
            Check.Equal(DiagnosticCodes.ForeignObjectCompared.Code, opaque.Code, opaque.Message);
            Check.Contains("opaque .NET objects", opaque.Message);
        }

        Diagnostic mixed = RejectedWith("fn f(a: List<Int>, b: List<Text>) -> Bool {\n    return same_items(a, b)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Equal("b", Underlined(mixed), "underlined");
        Diagnostic single = RejectedWith("fn f(a: Int) -> Bool {\n    return is_sorted(a)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("'is_sorted' takes a list", single.Message);
    }

    private static async Task A_written_list_takes_its_item_type_from_the_other_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn f(bytes: List<Byte>, names: List<Text>) -> Bool {\n    return same_items([1, 2], bytes) and same_items([], names) and is_sorted([]) and same_items([], [])\n}\n");
        Check.Equal(0, file.AllDiagnostics.Count(static d => d.Severity == Severity.Error), "no errors");
    }
}
