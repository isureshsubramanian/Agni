using Agni.Core;
using Agni.Fallbacks;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Examples;

internal static class ExampleCaseTests
{
    private const string Clamp =
        "fn clamp(n: Int) -> Int\n    requires n >= 0 and n <= 50\n    ensures result >= 0 and result <= 10\n{\n    if n > 10 {\n        return 10\n    }\n    return n\n}\n";

    [Test(Smoke = true)]
    private static async Task Generated_cases_are_valid_and_repeatable(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("requires and results", Cases_meet_the_requires_lines_and_show_the_result_the_code_gives),
            ("repeatability", The_same_file_always_gives_the_same_cases),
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

    private static async Task Cases_meet_the_requires_lines_and_show_the_result_the_code_gives(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath("examples-shop.agni"), cancellationToken).ConfigureAwait(false);
        ExampleFunction total = Only(await ExamplesAsync(text, cancellationToken).ConfigureAwait(false), "total_cents");
        Check.Equal(ExampleCases.PerFunction, total.Cases.Count, "a few cases");
        CoreProgram program = CoreKit.Lower(text, "f40.agni");
        for (int i = 0; i < total.Cases.Count; i++)
        {
            ExampleCase example = total.Cases[i];
            Check.Equal("total_cents-" + (i + 1), example.Id[..^5], "stable sequence");
            Check.True(example.Id[^4..].All(static c => char.IsAsciiHexDigitLower(c)), "four lowercase hex digits");
            long quantity = long.Parse(example.Inputs[0].Text, System.Globalization.CultureInfo.InvariantCulture);
            long price = long.Parse(example.Inputs[1].Text, System.Globalization.CultureInfo.InvariantCulture);
            Check.True(quantity is >= 0 and <= 100 && price is >= 0 and <= 10000, "meets the requires lines: " + example.Reading);
            CoreRunResult run = await CoreInterpreter.CallAsync(program, "total_cents", [quantity, price], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
            Check.Equal(ExampleCases.Source(run.Value, CoreType.IntType, program), example.Result, "the result the code gives");
            Check.Equal($"total_cents: quantity = {quantity}, price = {price} gives {example.Result}", example.Reading, "reading");
        }

        Check.Equal(3, total.Cases.Select(static c => c.Result).Distinct(StringComparer.Ordinal).Count(), "different results are preferred");
    }

    private static async Task The_same_file_always_gives_the_same_cases(CancellationToken cancellationToken)
    {
        IReadOnlyList<ExampleFunction> first = await ExamplesAsync(Clamp, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ExampleFunction> second = await ExamplesAsync(Clamp, cancellationToken).ConfigureAwait(false);
        Check.Equal(
            string.Join("\n", first.SelectMany(static f => f.Cases).Select(static c => c.Id + " " + c.Reading)),
            string.Join("\n", second.SelectMany(static f => f.Cases).Select(static c => c.Id + " " + c.Reading)),
            "fixed seed");
        Check.Equal(1UL, ExampleCases.Seed, "the seed is the fixed seed of generated tests (D-238)");
    }

    [Test]
    private static async Task Shown_values_are_written_as_short_source(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("literal forms", Records_absent_values_and_text_are_written_as_code),
            ("Set source", Sets_are_written_as_source),
            ("length limit", Every_shown_value_is_short),
            ("sets and nested records", Sets_and_nested_records_get_example_cases),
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

    private static async Task Records_absent_values_and_text_are_written_as_code(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath("examples-shop.agni"), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ExampleFunction> functions = await ExamplesAsync(text, cancellationToken).ConfigureAwait(false);
        ExampleCase step = Only(functions, "step_right").Cases[0];
        Check.True(step.Inputs[0].Text.StartsWith("Point(x: ", StringComparison.Ordinal) && step.Result.StartsWith("Point(x: ", StringComparison.Ordinal), step.Reading);
        Check.Equal("    assert step_right(" + step.Inputs[0].Text + ") == " + step.Result + "\n", step.TestBody, "body");
        string[] halves = [.. Only(functions, "half").Cases.Select(static c => c.Result)];
        Check.True(halves.All(static h => h == "None" || h.StartsWith("Some(", StringComparison.Ordinal)), string.Join(", ", halves));
        Check.True(Only(functions, "greet").Cases.All(static c => c.Result.StartsWith("\"hi ", StringComparison.Ordinal)), "text is quoted");
    }

    private static async Task Sets_are_written_as_source(CancellationToken cancellationToken)
    {
        const string Source = "fn echo(s: Set<Int>) -> Set<Int>\n    requires s.length > 0\n    ensures result == s\n{\n    return s\n}\n";
        ExampleFunction echo = Only(await ExamplesAsync(Source, cancellationToken).ConfigureAwait(false), "echo");
        Check.True(echo.Cases.Count > 0, echo.Reason);
        foreach (ExampleCase example in echo.Cases)
        {
            string shown = example.Inputs.Single().Text;
            Check.True(shown.StartsWith("Set([", StringComparison.Ordinal) && shown.EndsWith("])", StringComparison.Ordinal) && shown != "Set([])", shown);
            Check.Equal(shown, example.Result, "the returned Set has the same source");
            CoreKit.Lower(Source + "test \"saved example\" {\n" + example.TestBody + "}\n", "f40.agni");
        }
    }

    private static async Task Every_shown_value_is_short(CancellationToken cancellationToken)
    {
        string wide = "fn same(n: Int, s: Text) -> Text\n    ensures result == s\n{\n    return s\n}\n";
        ExampleFunction same = Only(await ExamplesAsync(wide, cancellationToken).ConfigureAwait(false), "same");
        Check.True(same.Cases.Count > 0, "cases found");
        foreach (ExampleCase example in same.Cases)
        {
            Check.True(example.Inputs.All(static i => i.Text.Length <= ExampleCases.LongestValue) && example.Result.Length <= ExampleCases.LongestValue, example.Reading);
        }
    }

    private static async Task Sets_and_nested_records_get_example_cases(CancellationToken cancellationToken)
    {
        const string source =
            "record Batch {\n    count: Int\n}\n\nrecord Order {\n    batch: Batch\n}\n\n"
            + "fn tags(items: Set<Int>) -> Set<Int>\n    ensures result == items\n{\n    return items\n}\n\n"
            + "fn unpack(order: Order) -> Order\n    ensures result == order\n{\n    return order\n}\n";
        IReadOnlyList<ExampleFunction> functions = await ExamplesAsync(source, cancellationToken).ConfigureAwait(false);
        ExampleFunction tags = Only(functions, "tags");
        Check.True(tags.Cases.Count > 0, "set examples: " + tags.Reason);
        Check.True(tags.Cases.All(static c => c.Inputs[0].Text.StartsWith("Set([", StringComparison.Ordinal) && c.Result.StartsWith("Set([", StringComparison.Ordinal)), "set literal");
        ExampleFunction unpack = Only(functions, "unpack");
        Check.True(unpack.Cases.Count > 0, "nested record examples: " + unpack.Reason);
        Check.True(unpack.Cases.All(static c => c.Inputs[0].Text.StartsWith("Order(batch: Batch(count: ", StringComparison.Ordinal)), "nested record literal");
    }

    [Test]
    private static async Task Unconfirmed_or_broken_cases_are_omitted(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("unconfirmed results", Functions_whose_result_cannot_be_confirmed_get_no_cases_with_the_reason),
            ("broken promises", Inputs_that_break_a_promise_are_never_offered_as_examples),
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

    private static async Task Functions_whose_result_cannot_be_confirmed_get_no_cases_with_the_reason(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath("examples-none.agni"), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ExampleFunction> functions = await ExamplesAsync(text, cancellationToken).ConfigureAwait(false);
        Check.Equal("names,bump", string.Join(",", functions.Select(static f => f.Name)), "only functions with an ensures line");
        Check.Equal(3, Only(functions, "names").Cases.Count, "a list result gets cases now that lists compare with ==");
        Check.Contains("changes a value it is given", Only(functions, "bump").Reason);
        Check.Equal(0, Only(functions, "bump").Cases.Count, "no cases for bump");
    }

    private static async Task Inputs_that_break_a_promise_are_never_offered_as_examples(CancellationToken cancellationToken)
    {
        string broken = "fn wrong(n: Int) -> Int\n    requires n >= 0 and n <= 20\n    ensures result <= 5\n{\n    return n\n}\n";
        ExampleFunction wrong = Only(await ExamplesAsync(broken, cancellationToken).ConfigureAwait(false), "wrong");
        Check.True(wrong.Cases.Count > 0, "some inputs keep the promise");
        Check.True(wrong.Cases.All(static c => int.Parse(c.Result, System.Globalization.CultureInfo.InvariantCulture) <= 5), "a broken promise is F16's report, not an example");
    }
}
