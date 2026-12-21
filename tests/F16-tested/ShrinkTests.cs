using System.Text.Json;
using Agni.Fallbacks;
using Agni.Tests.InLanguageTests;
using Agni.TestRunner;
using static Agni.Tests.Tested.GeneratedKit;

namespace Agni.Tests.Tested;

internal static class ShrinkTests
{
    private static async Task<GeneratedFunctionReport> BrokenAsync(string source, string name, CancellationToken cancellationToken, ulong seed = FixedSeed)
    {
        GeneratedReport report = await RunAsync(source, cancellationToken, Options with { Seed = seed }).ConfigureAwait(false);
        GeneratedFunctionReport function = Only(report, name);
        Check.Equal(GeneratedOutcome.Broken, function.Outcome, name + " outcome: " + function.Reason + function.Message);
        return function;
    }

    [Test(Smoke = true)]
    private static async Task Whole_number_inputs_shrink_to_the_failure_boundary(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("positive boundary", A_failing_whole_number_is_shrunk_to_the_smallest_that_still_fails),
            ("negative and overflow boundaries", A_negative_failure_is_shrunk_toward_zero_and_overflow_edges_stay),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_failing_whole_number_is_shrunk_to_the_smallest_that_still_fails(CancellationToken cancellationToken)
    {
        const string source = "fn small(x: Int) -> Int\n    ensures result < 50\n{\n    return x\n}\n";
        for (ulong seed = 1; seed <= 12; seed++)
        {
            GeneratedFunctionReport broken = await BrokenAsync(source, "small", cancellationToken, seed).ConfigureAwait(false);
            Check.Equal("50", broken.FailingInput.Single().Text, "seed " + seed);
            Check.Equal("small(50)", broken.Call, "call");
        }
    }

    private static async Task A_negative_failure_is_shrunk_toward_zero_and_overflow_edges_stay(CancellationToken cancellationToken)
    {
        GeneratedFunctionReport negative = await BrokenAsync(
            "fn positive(x: Int) -> Int\n    ensures result >= -7\n{\n    return x\n}\n", "positive", cancellationToken).ConfigureAwait(false);
        Check.Equal("-8", negative.FailingInput.Single().Text, "negative");
        GeneratedFunctionReport overflow = await BrokenAsync(
            "fn next(x: Int) -> Int\n    requires x >= 0\n    ensures result > x\n{\n    return x + 1\n}\n", "next", cancellationToken).ConfigureAwait(false);
        Check.Equal("9223372036854775807", overflow.FailingInput.Single().Text, "the only failing value stays");
    }

    [Test]
    private static Task Structured_inputs_shrink_their_contents(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("collection and record", Collection_and_record_inputs_shrink_their_contents),
                ("choice fields", A_failing_choice_is_shrunk_toward_a_case_with_fewer_fields),
            ], cancellationToken);

    private static async Task Collection_and_record_inputs_shrink_their_contents(CancellationToken cancellationToken)
    {
        (string Name, string Source, Action<string> CheckInput)[] cases =
        [
            ("few",
                "fn few(xs: List<Int>) -> Int\n    ensures result < 3\n{\n    return xs.length\n}\n",
                static text => Check.Equal("[0, 0, 0]", text, "three items of zero")),
            ("unique",
                "fn unique(xs: Set<Int>) -> Int\n    ensures result == 0\n{\n    return xs.length\n}\n",
                static text => Check.Equal("Set([0])", text, "one item of zero")),
            ("short",
                "fn short(t: Text) -> Text\n    ensures result == \"\"\n{\n    return t\n}\n",
                static text => Check.Equal("\"a\"", text, "one letter")),
            ("few_items",
                "fn few_items(s: Set<Int>) -> Int\n    ensures result < 3\n{\n    return s.length\n}\n",
                static text => Check.Equal("Set([0, 1, 2])", text, "a set of three different items")),
            ("pair_only",
                "fn pair_only(xs: List<Int>) -> Int\n    requires xs.length == 2\n    ensures result < 0\n{\n    return xs.length\n}\n",
                static text => Check.Equal("[0, 0]", text, "a list of the length the requires asks for")),
            ("cost",
                "record Item {\n    price: Int\n    count: Int\n}\n\nfn cost(item: Item) -> Int\n    ensures result < 20\n{\n    return item.price + item.count\n}\n",
                static text =>
                {
                    Check.True(text is "Item(price: 20, count: 0)" or "Item(price: 0, count: 20)" || text.StartsWith("Item(price: ", StringComparison.Ordinal), "a record: " + text);
                    string[] numbers = [.. text.Split(['(', ')', ',', ':', ' '], StringSplitOptions.RemoveEmptyEntries).Where(static t => char.IsAsciiDigit(t[0]) || t[0] == '-')];
                    Check.Equal(20L, numbers.Sum(static n => long.Parse(n, System.Globalization.CultureInfo.InvariantCulture)), "no field can be lowered any more: " + text);
                }),
        ];

        foreach (var row in cases)
        {
            try
            {
                GeneratedFunctionReport broken = await BrokenAsync(row.Source, row.Name, cancellationToken).ConfigureAwait(false);
                row.CheckInput(broken.FailingInput.Single().Text);
            }
            catch (Exception error) when (error is CheckFailedException or InvalidOperationException)
            {
                throw new CheckFailedException(row.Name + ": " + error.Message, error);
            }
        }
    }

    private static async Task A_failing_choice_is_shrunk_toward_a_case_with_fewer_fields(CancellationToken cancellationToken)
    {
        const string source = "choice Shape { Circle(radius: Int), Dot }\n\nfn size(shape: Shape) -> Int\n    ensures result != 0\n{\n    match shape {\n        Circle(r) => return r\n        Dot => return 1\n    }\n}\n";
        GeneratedFunctionReport broken = await BrokenAsync(source, "size", cancellationToken).ConfigureAwait(false);
        Check.Equal("Circle(radius: 0)", broken.FailingInput.Single().Text, "the smallest circle");
        const string fewer = "choice Shape { Circle(radius: Int), Dot }\n\nfn flat(shape: Shape) -> Int\n    ensures result == 1\n{\n    match shape {\n        Circle(r) => return 2\n        Dot => return 2\n    }\n}\n";
        GeneratedFunctionReport dot = await BrokenAsync(fewer, "flat", cancellationToken).ConfigureAwait(false);
        Check.Equal("Dot", dot.FailingInput.Single().Text, "a case without fields wins");
    }

    [Test]
    private static async Task The_shrunk_input_is_the_same_for_the_same_seed_and_the_saved_test_still_fails(CancellationToken cancellationToken)
    {
        const string source = "fn small(x: Int, label: Text) -> Int\n    ensures result < 50\n{\n    return x\n}\n";
        GeneratedFunctionReport first = await BrokenAsync(source, "small", cancellationToken, 7).ConfigureAwait(false);
        GeneratedFunctionReport second = await BrokenAsync(source, "small", cancellationToken, 7).ConfigureAwait(false);
        Check.Equal(first.Call, second.Call, "same seed, same shrunk call");
        Check.Equal("small(50, \"\")", first.Call, "both parameters are small");
        Check.Equal(Agni.Core.CoreRunOutcome.Stopped, (await RunSavedAsync(source, first, cancellationToken).ConfigureAwait(false)).Outcome, "saved test fails");
    }

    [Test]
    private static async Task The_seed_option_changes_the_start_and_is_shown_and_a_bad_seed_is_a_usage_error(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-seed");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "s.agni"), "fn small(x: Int) -> Int\n    ensures result < 50\n{\n    return x\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "s.agni", "--generated", "--seed", "7").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Contains("input: x = 50\n", result.Output);
        Check.Contains("(seed 7, up to 100 inputs per function)", result.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "test", "s.agni", "--generated", "--seed", "9", "--json").ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal(9, doc.RootElement.GetProperty("seed").GetInt32(), "seed in json");
        foreach (string bad in new[] { "abc", "-1", "1.5", "99999999999999999999999" })
        {
            ProcessResult usage = await kit.AgniAsync(cancellationToken, "test", "s.agni", "--generated", "--seed", bad).ConfigureAwait(false);
            Check.Equal(2, usage.ExitCode, "exit code for " + bad);
            Check.Contains("--seed needs a whole number", usage.Error);
        }

        ProcessResult alone = await kit.AgniAsync(cancellationToken, "test", "s.agni", "--seed", "3").ConfigureAwait(false);
        Check.Equal(2, alone.ExitCode, "without --generated");
        Check.Contains("--seed works only together with --generated", alone.Error);
    }
}
