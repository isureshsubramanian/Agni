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
        + "fn echo(words: Text) -> Text\n    ensures result == words\n{\n    return words\n}\n\n"
        + "fn or_zero(found: Int?) -> Int\n    ensures result == 0 or found == Some(result)\n{\n    match found {\n        Some(n) => return n\n        None => return 0\n    }\n}\n\n"
        + "fn bump(mut x: Int)\n    requires x >= 0 and x < 1000\n    ensures x == old(x) + 1\n{\n    x += 1\n}\n";

    [Test(Smoke = true)]
    private static async Task Correct_functions_survive_reproducibly(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("fixed seed", Correct_functions_survive_with_a_fixed_seed),
            ("repeatability", The_same_seed_gives_the_same_answer),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Correct_functions_survive_with_a_fixed_seed(CancellationToken cancellationToken)
    {
        GeneratedReport report = await RunAsync(Correct, cancellationToken).ConfigureAwait(false);
        foreach (string name in new[] { "withdraw", "magnitude", "corners", "count", "echo", "or_zero", "bump", "Item.total" })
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

    [Test]
    private static async Task Requires_lines_filter_the_inputs(CancellationToken cancellationToken)
    {
        const string source = "fn safe_divide(top: Int, bottom: Int) -> Int\n    requires bottom != 0\n    requires top >= -1000 and top <= 1000\n    ensures result >= -1000 and result <= 1000\n{\n    return top / bottom\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport function = Only(report, "safe_divide");
        Check.Equal(GeneratedOutcome.Tested, function.Outcome, "no division by zero is ever tried: " + function.Message);
        Check.True(function.InputsSkipped > 0, "inputs that break a requires line are skipped, not run");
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
        Check.Equal("none of the 1000 generated inputs met its requires lines", exact.Reason, "reason");
        Check.Equal(2, report.NotTested, "not tested");
    }

    [Test]
    private static async Task A_function_that_never_finishes_is_stopped_by_the_step_budget(CancellationToken cancellationToken)
    {
        const string source = "fn spin(x: Int) -> Int\n    ensures result == x\n{\n    var i = 0\n    while i >= 0 {\n        i = 0\n    }\n    return x\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken, Options with { StepBudget = 10_000 }).ConfigureAwait(false);
        GeneratedFunctionReport spin = Only(report, "spin");
        Check.Equal(GeneratedOutcome.Broken, spin.Outcome, "outcome");
        Check.Contains("budget of 10000 steps", spin.Message);
    }
}
