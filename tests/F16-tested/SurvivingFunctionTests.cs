using Agni.Fallbacks;
using Agni.TestRunner;
using static Agni.Tests.Tested.GeneratedKit;

namespace Agni.Tests.Tested;

internal static class SurvivingFunctionTests
{
    private const string Correct =
        "record Item {\n    price: Int\n    count: Int\n\n    fn total() -> Int\n        requires price >= 0 and price <= 1000 and count >= 0 and count <= 1000\n        ensures result == price * count\n    {\n        return price * count\n    }\n}\n\n"
        + "choice Shape { Circle(radius: Int), Square(side: Int), Dot }\n\n"
        + "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result == balance - amount\n{\n    return balance - amount\n}\n\n"
        + "fn magnitude(x: Int) -> Int\n    requires x > -1000000 and x < 1000000\n    ensures result >= 0\n    ensures result == x or result == -x\n{\n    if x < 0 {\n        return -x\n    }\n    return x\n}\n\n"
        + "fn corners(shape: Shape) -> Int\n    ensures result == 0 or result == 4\n{\n    match shape {\n        Square(_) => return 4\n        else => return 0\n    }\n}\n\n"
        + "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\n"
        + "type Small = Int where value >= 1 and value <= 9\n\n"
        + "choice Price { Free, Paid(amount: Small) }\n\n"
        + "fn map_count(xs: Map<Small, List<Price>>) -> Int\n    requires xs.length > 0\n    ensures result > 0\n{\n    return xs.length\n}\n\n"
        + "fn set_count(xs: Set<Small>) -> Int\n    requires xs.length > 0\n    ensures result > 0\n{\n    return xs.length\n}\n\n"
        + "fn echo(words: Text) -> Text\n    ensures result == words\n{\n    return words\n}\n\n"
        + "fn or_zero(found: Int?) -> Int\n    ensures result == 0 or found == Some(result)\n{\n    match found {\n        Some(n) => return n\n        None => return 0\n    }\n}\n\n"
        + "fn bump(mut x: Int)\n    requires x >= 0 and x < 1000\n    ensures x == old(x) + 1\n{\n    x += 1\n}\n";

    [Test(Smoke = true)]
    private static Task Correct_functions_survive_with_reproducible_filtered_inputs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("fixed seed", Correct_functions_survive_with_a_fixed_seed),
                ("repeatability", The_same_seed_gives_the_same_answer),
                ("requires filter", Requires_lines_filter_the_inputs),
                ("lookups with zero, one or two matches", static async token =>
                {
                    (string Type, string Declaration)[] types =
                    [
                        ("Int", ""),
                        ("Text", ""),
                        ("Bool", ""),
                        ("Color", "choice Color { Red, Green, Blue }"),
                        ("Label", "record Label { text: Text }"),
                        ("Score", "type Score = Int where value >= -100 and value <= 100"),
                    ];
                    foreach ((string type, string declaration) in types)
                    {
                        string source = $$"""
                            {{declaration}}
                            fn count(items: List<{{type}}>, wanted: {{type}}) -> Int {
                                var total = 0
                                for item in items {
                                    if item == wanted { total += 1 }
                                }
                                return total
                            }

                            fn valid(items: List<{{type}}>, wanted: {{type}}) -> Int
                                requires items.length == 4
                                ensures result >= 0 and result <= 4
                            { return count(items, wanted) }
                            """;
                        GeneratedReport correct = await RunAsync(source, token).ConfigureAwait(false);
                        Survives(correct, "valid");

                        string probes = string.Join("\n\n", Enumerable.Range(0, 3).Select(matches => $$"""
                            fn refuse_{{matches}}(items: List<{{type}}>, wanted: {{type}}) -> Int
                                requires items.length == 4
                                ensures result != {{matches}}
                            { return count(items, wanted) }
                            """));
                        GeneratedReport observed = await RunAsync(source + "\n\n" + probes, token).ConfigureAwait(false);
                        for (int matches = 0; matches < 3; matches++)
                        {
                            Caught(observed, "refuse_" + matches, "ensures result != " + matches);
                        }
                    }
                }),
                ("ordinary collection length cap", static async rowToken =>
                {
                    const string source = "fn count(xs: List<Int>) -> Int\n    requires xs.length <= 10\n    ensures result != 9\n{\n    return xs.length\n}\n";
                    GeneratedReport report = await RunAsync(source, rowToken).ConfigureAwait(false);
                    Check.Equal(0, Only(report, "count").InputsSkipped, "every generated input meets the length upper bound");
                    Agni.Core.CoreProgram program = Functions.CoreKit.Lower(
                        source + "\nfn main() { print(\"{count([0, 0, 0, 0, 0, 0, 0, 0, 0])}\") }\n", "gen.agni");
                    Agni.Core.CoreRunResult run = await Agni.Core.CoreInterpreter.RunMainAsync(program, TextWriter.Null, null, rowToken).ConfigureAwait(false);
                    Check.Equal(Agni.Core.CoreRunOutcome.Stopped, run.Outcome, "a nine-item input breaks the sampled promise");
                    Check.Contains("count broke its promise ensures result != 9", run.StopMessage ?? string.Empty);
                }),
                ("explicit list and set lengths", static async rowToken =>
                {
                    GeneratedReport report = await RunAsync("""
                        fn list_edge(xs: List<Int>) -> Int
                            requires xs.length <= 9
                            ensures result != 9
                        { return xs.length }

                        fn set_exact(xs: Set<Int>) -> Int
                            requires xs.length == 7
                            ensures result != 7
                        { return xs.length }
                        """, rowToken, Options with { Inputs = 1 }).ConfigureAwait(false);
                    Check.Equal(1, Caught(report, "list_edge", "ensures result != 9").InputsTried, "list endpoint is tried before sampling");
                    Check.Equal(1, Caught(report, "set_exact", "ensures result != 7").InputsTried, "exact set length is tried before sampling");
                }),
                ("shared budget for set item range checks", static async rowToken =>
                {
                    GeneratedReport report = await RunAsync("""
                        fn valid(n: Int) -> Bool { return n >= 0 or n < 0 }
                        fn pair(n: Int) -> Bool { return valid(n) and valid(n) }
                        fn slow(n: Int) -> Bool { return pair(n) and pair(n) }
                        type Key = Int where slow(value)

                        fn one(xs: Set<Key>) -> Int
                            requires xs.length == 1
                            ensures result > 0
                        { return xs.length }

                        fn many(xs: Set<Key>) -> Int
                            requires xs.length == 128
                            ensures result > 0
                        { return xs.length }
                        """, rowToken, Options with { Inputs = 1, StepBudget = 500 }).ConfigureAwait(false);
                    Check.Equal(GeneratedOutcome.Tested, Only(report, "one").Outcome, "one item fits the step budget");
                    GeneratedFunctionReport many = Only(report, "many");
                    Check.Equal(GeneratedOutcome.NotTested, many.Outcome, "a large set uses up the shared step budget");
                    Check.Equal(0, many.InputsTried, "the over-budget set never reaches the function");
                    Check.Contains("met its requires lines or type rules", many.Reason);
                }),
                ("both map and text range endpoints", static async rowToken =>
                {
                    GeneratedReport report = await RunAsync("""
                        fn map_low(xs: Map<Int, Int>) -> Int
                            requires 7 <= xs.length and xs.length <= 9
                            ensures result != 7
                        { return xs.length }

                        fn map_high(xs: Map<Int, Int>) -> Int
                            requires 7 <= xs.length and xs.length <= 9
                            ensures result != 9
                        { return xs.length }

                        fn text_low(xs: Text) -> Int
                            requires xs.length >= 9 and xs.length < 12
                            ensures result != 9
                        { return xs.length }

                        fn text_high(xs: Text) -> Int
                            requires xs.length >= 9 and xs.length < 12
                            ensures result != 11
                        { return xs.length }
                        """, rowToken, Options with { Inputs = 1 }).ConfigureAwait(false);
                    Check.Equal(1, Caught(report, "map_low", "ensures result != 7").InputsTried, "map lower endpoint");
                    Check.Equal(2, Caught(report, "map_high", "ensures result != 9").InputsTried, "map upper endpoint");
                    Check.Equal(1, Caught(report, "text_low", "ensures result != 9").InputsTried, "text lower endpoint");
                    Check.Equal(2, Caught(report, "text_high", "ensures result != 11").InputsTried, "text upper endpoint");
                }),
                ("async functions", Async_functions_are_run_to_the_end_and_tested),
                ("proved long loop", A_completely_proved_loop_is_not_broken_by_the_step_budget),
                ("too slow on some inputs", static async rowToken =>
                {
                    GeneratedReport report = await RunAsync("""
                        fn climb(n: Int) -> Int
                            requires n >= 0 and n <= 1000
                            ensures result >= 0
                        {
                            var i = 0
                            while i < n {
                                i = i + 1
                            }
                            return i
                        }
                        """, rowToken, Options with { StepBudget = 2_000 }).ConfigureAwait(false);
                    GeneratedFunctionReport climb = Only(report, "climb");
                    Check.Equal(GeneratedOutcome.TooSlow, climb.Outcome, "a used-up budget is too slow, not broken");
                    Check.True(climb.SlowInputs > 0 && climb.SlowInputs < climb.InputsTried, "some inputs passed and some were too slow: " + climb.SlowInputs + " of " + climb.InputsTried);
                    Check.Contains("used up its budget of 2,000 steps on this input, so it was not checked", climb.Message);
                    Check.True(!report.Fails, "a too slow function with passing inputs does not fail the run");
                }),
                ("broken wins over too slow", static async rowToken =>
                {
                    GeneratedReport report = await RunAsync("""
                        fn fall(n: Int) -> Int
                            requires n >= 0 and n <= 1000
                            ensures result < 990
                        {
                            var i = 0
                            while i < 1000 - n {
                                i = i + 1
                            }
                            return n
                        }
                        """, rowToken, Options with { StepBudget = 2_000 }).ConfigureAwait(false);
                    GeneratedFunctionReport fall = Only(report, "fall");
                    Check.Equal(GeneratedOutcome.Broken, fall.Outcome, "a real failure wins over too slow inputs");
                    Check.Contains("ensures result < 990", fall.Message);
                    Check.True(report.Fails, "a broken function fails the run");
                }),
            ], cancellationToken);

    private static async Task Correct_functions_survive_with_a_fixed_seed(CancellationToken cancellationToken)
    {
        GeneratedReport report = await RunAsync(Correct, cancellationToken).ConfigureAwait(false);
        foreach (string name in new[] { "withdraw", "magnitude", "corners", "count", "map_count", "set_count", "echo", "or_zero", "bump", "Item.total" })
        {
            Survives(report, name);
        }

        Check.Equal(0, report.Broken, "broken");
        Check.Equal(FixedSeed, report.Seed, "seed");
    }

    private static async Task The_same_seed_gives_the_same_answer(CancellationToken cancellationToken)
    {
        const string source = "fn pick(xs: List<Int>, at: Int) -> Int\n    ensures result < 50\n{\n    if at >= 0 and at < xs.length {\n        return xs[at]\n    }\n    return 0\n}\n";
        GeneratedReport first = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedReport second = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport a = Only(first, "pick");
        GeneratedFunctionReport b = Only(second, "pick");
        Check.Equal(GeneratedOutcome.Broken, a.Outcome, "outcome");
        Check.Equal(a.Call, b.Call, "the same failing input");
        Check.Equal(a.InputsTried, b.InputsTried, "found at the same input");
    }

    private static async Task Requires_lines_filter_the_inputs(CancellationToken cancellationToken)
    {
        const string source = "fn safe_divide(top: Int, bottom: Int) -> Int\n    requires bottom != 0\n    requires top >= -1000 and top <= 1000\n    ensures result >= -1000 and result <= 1000\n{\n    return top / bottom\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport function = Only(report, "safe_divide");
        Check.Equal(GeneratedOutcome.Tested, function.Outcome, "no division by zero is ever tried: " + function.Message);
        Check.True(function.InputsSkipped > 0, "inputs that break a requires line are skipped, not run");
    }

    private static async Task Async_functions_are_run_to_the_end_and_tested(CancellationToken cancellationToken)
    {
        const string source =
            "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\n"
            + "async fn both(xs: List<Int>) -> Int\n    ensures result == count(xs) * 2\n{\n    let (a, b) = await parallel { count(xs), count(xs) }\n    return a + b\n}\n\n"
            + "async fn inner(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n + n\n{\n    return n + n\n}\n\n"
            + "async fn outer(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n * 2 + 1\n{\n    let a = await inner(n)\n    return a + 1\n}\n\n"
            + "async fn wrong(xs: List<Int>) -> Int\n    ensures result == count(xs) + 1\n{\n    let (a, b) = await parallel { count(xs), 0 }\n    return a + b\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        Survives(report, "both");
        Survives(report, "inner");
        Survives(report, "outer");
        GeneratedFunctionReport wrong = Caught(report, "wrong", "wrong broke its promise ensures result == count(xs) + 1");
        Check.Equal("await wrong([])", wrong.Call, "the saved call awaits the async fn");
        Check.Equal(Agni.Core.CoreRunOutcome.Stopped, (await RunSavedAsync(source, wrong, cancellationToken).ConfigureAwait(false)).Outcome, "the saved test fails in the interpreter");
    }

    private static async Task A_completely_proved_loop_is_not_broken_by_the_step_budget(CancellationToken cancellationToken)
    {
        const string source =
            "fn countdown(start: Int) -> Int\n    requires start >= 0\n    ensures result == 0\n{\n    var n = start\n    while n > 0\n        invariant n >= 0\n        decreases n\n    {\n        n = n - 1\n    }\n    return n\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        Survives(report, "countdown");
    }

    [Test]
    private static async Task Functions_that_cannot_be_given_inputs_are_reported_as_not_tested_with_the_reason(CancellationToken cancellationToken)
    {
        const string source =
            "fn same<T>(x: T) -> T\n    ensures true\n{\n    return x\n}\n\n"
            + "fn exact(x: Int) -> Int\n    requires x == 123456789\n    ensures result == x\n{\n    return x\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport generic = Only(report, "same");
        Check.Equal(GeneratedOutcome.NotTested, generic.Outcome, "generic");
        Check.Contains("type parameter", generic.Reason);
        GeneratedFunctionReport exact = Only(report, "exact");
        Check.Equal(GeneratedOutcome.NotTested, exact.Outcome, "nothing meets the requires line");
        Check.Equal("none of the 1000 generated inputs met its requires lines or type rules", exact.Reason, "reason");
        Check.Equal(2, report.NotTested, "not tested");
    }

    [Test]
    private static async Task A_function_that_never_finishes_is_stopped_by_the_step_budget(CancellationToken cancellationToken)
    {
        const string source = "fn spin(x: Int) -> Int\n    ensures result == x\n{\n    var i = 0\n    while i >= 0 {\n        i = 0\n    }\n    return x\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken, Options with { StepBudget = 10_000 }).ConfigureAwait(false);
        GeneratedFunctionReport spin = Only(report, "spin");
        Check.Equal(GeneratedOutcome.TooSlow, spin.Outcome, "outcome");
        Check.Contains("budget of 10,000 steps", spin.Message);
        Check.True(spin.NothingChecked && report.Fails, "every input was too slow, so the run fails");
    }
}
