using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyUseTests
{
    private const string Checks =
        "fn main() {\n    print(\"{is_sorted([1, 2, 2])} {is_sorted([3, 1])} {is_sorted([])} {same_items([1, 2, 2], [2, 1, 2])} {same_items([1, 1, 2], [2, 2, 1])} {same_items([1], [1, 1])}\")\n}\n";

    private const string ExpectedChecks = "true false true true false false\n";

    private static string ReadingOf(string header, string promise)
    {
        CheckedFile file = CheckText(header + "\n    " + promise + "\n{\n    return values\n}\n");
        ContractSheet sheet = SheetBuilder.Build(file.Tree, checkedFile: file);
        return sheet.Functions[0].Promises[0].Reading;
    }

    [Test(Smoke = true)]
    private static async Task Interpreted_properties_return_answers_and_enforce_promises(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("integer answers", The_properties_give_the_right_answers_when_interpreted),
            ("broken integer promise", A_broken_property_promise_stops_the_program),
            ("mixed item types", PropertyAnyTypeTests.Items_of_any_type_give_the_right_answers_when_interpreted),
            ("broken same-items promise", PropertyAnyTypeTests.A_broken_text_promise_stops_the_program),
            ("text order", PropertyTextTests.Is_sorted_on_texts_uses_character_code_order_when_interpreted),
            ("broken text order", PropertyTextTests.A_broken_text_order_stops_the_program_at_run_time),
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

    private static async Task The_properties_give_the_right_answers_when_interpreted(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(Checks, cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(ExpectedChecks, run.Output, "output");
    }

    private static async Task A_broken_property_promise_stops_the_program(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn keep(values: List<Int>) -> List<Int>\n    ensures is_sorted(result)\n{\n    return values\n}\n\nfn main() {\n    print(\"{keep([2, 1])}\")\n}\n",
            cancellationToken,
            path: "f42.agni").ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: keep broke its promise ensures is_sorted(result) at f42.agni:4:5");
    }

    [Test]
    private static async Task Compiled_properties_return_the_expected_answers(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("integers", The_properties_give_the_right_answers_when_compiled),
            ("mixed item types", PropertyAnyTypeTests.Items_of_any_type_give_the_right_answers_when_compiled),
            ("text order", PropertyTextTests.Is_sorted_on_texts_gives_the_same_answers_when_compiled),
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

    private static async Task The_properties_give_the_right_answers_when_compiled(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f42-run");
        await kit.WriteAsync("checks.agni", Checks, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "checks.agni").ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(ExpectedChecks, run.Output, "output");
    }

    [Test]
    private static async Task The_sort_sample_runs_and_sorts(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(await PropertyKit.SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false), cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("[1, 1, 2, 3] [] [5]\n", run.Output, "output");
    }

    [Test]
    private static async Task Properties_are_checked_when_binding_promises_and_names(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("reserved property name", A_function_may_not_take_the_name_of_a_property),
            ("text list promise", Is_sorted_takes_a_list_of_texts_in_a_promise),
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

    private static async Task A_function_may_not_take_the_name_of_a_property(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn same_items(a: List<Int>, b: List<Int>) -> Bool {\n    return true\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
        Check.Contains("'same_items' is the name of a built-in function", error.Message);
    }

    private static async Task Is_sorted_takes_a_list_of_texts_in_a_promise(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn f(names: List<Text>) -> Bool\n    ensures result == is_sorted(names)\n{\n    return is_sorted(names)\n}\n"));
    }

    [Test]
    private static async Task Passing_a_list_to_a_property_does_not_share_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn copy(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    var made: List<Int> = []\n    for i in 0..values.length\n"
            + "        invariant same_items(made, values[0..i])\n    {\n        mut made.push(values[i])\n    }\n    return made\n}\n");
        Check.Equal(0, file.AllDiagnostics.Count(static d => d.Code == DiagnosticCodes.CollectionCopied.Code), "no copy note");
    }

    [Test(Smoke = true)]
    private static async Task Contract_sheets_render_properties_in_plain_words(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("sort sample", The_contract_sheet_reads_the_sort_promise_in_plain_words),
            ("each property", Each_property_has_its_own_plain_reading),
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

    private static async Task The_contract_sheet_reads_the_sort_promise_in_plain_words(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "the result is in order and has exactly the same items as values",
            ReadingOf("fn sort(values: List<Int>) -> List<Int>", "ensures is_sorted(result) and same_items(result, values)"),
            "reading");
    }

    private static async Task Each_property_has_its_own_plain_reading(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "values contains no NaN and each item is less than or equal to the next",
            ReadingOf("fn f(values: List<Float>) -> List<Float>", "requires is_sorted(values)"),
            "Float is_sorted");
        Check.Equal(
            "the result contains no NaN and each item is less than or equal to the next and has exactly the same items as values",
            ReadingOf("fn sort(values: List<Float>) -> List<Float>", "ensures is_sorted(result) and same_items(result, values)"),
            "Float sort");
        Check.Equal("values is in order", ReadingOf("fn f(values: List<Int>) -> List<Int>", "requires is_sorted(values)"), "is_sorted");
        Check.Equal(
            "the result has exactly the same items as values",
            ReadingOf("fn f(values: List<Int>) -> List<Int>", "ensures same_items(result, values)"),
            "same_items");
        Check.Equal(
            "the result is in order and the length of the result is at least 1",
            ReadingOf("fn f(values: List<Int>) -> List<Int>", "ensures is_sorted(result) and result.length >= 1"),
            "joined with another condition");
    }

    [Test]
    private static async Task Verify_on_the_command_line_proves_the_sort_sample(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f42-verify");
        await kit.WriteAsync("sort.agni", await PropertyKit.SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "--all-proved", "sort.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "everything is proved. " + result.Output + result.Error);
        Check.Contains("Proved    insertion_sort  ensures is_sorted(result) and same_items(result, values)\n", result.Output);
    }

    [Test(Smoke = true)]
    private static async Task Each_standard_fact_is_proved_once_and_the_kernel_accepts_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<StandardStepResult> results = StandardFacts.Check(cancellationToken);
        Check.True(results.Count >= StandardFacts.All.Count, "every standard fact has steps");
        foreach (StandardStepResult result in results)
        {
            Check.True(result.Accepted, $"{result.Fact} / {result.Step}: {result.Reason}");
        }
    }
}
