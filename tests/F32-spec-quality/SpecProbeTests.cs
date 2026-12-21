using Agni.SpecQuality;
using Agni.TestRunner;

namespace Agni.Tests.SpecQuality;

internal static class SpecProbeTests
{
    private const string Small = "type Small = Int where value >= 0 and value <= 3\n\n";

    private const string Tally =
        "record Tally {\n    name: Text\n    count: Int\n}\n\n"
        + "fn tally(n: Int) -> Tally\n    requires n >= 0\n    ensures result.count >= 0\n{\n    return Tally(name: \"t\", count: n)\n}\n";

    private const string Light =
        "choice Light {\n    Red\n    Green\n}\n\n"
        + "fn light(go: Bool) -> Light\n    ensures result == Red or result == Green\n{\n    if go {\n        return Green\n    }\n    return Red\n}\n";

    private const string Half =
        "fn half(n: Int) -> Int?\n    ensures result == None or n >= 0\n{\n"
        + "    if n < 0 {\n        return None\n    }\n    return Some(n / 2)\n}\n";

    private static SpecSource Source(string text) => new("probe.agni", text);

    private static async Task Expect(Task<ProbeResult> probe, ProbeAnswer answer, string? reasonOrInput = null)
    {
        ProbeResult result = await probe.ConfigureAwait(false);
        string inputs = string.Join(", ", result.Inputs.Select(static i => i.Name + " = " + i.Value));
        Check.Equal(answer, result.Answer, "answer (reason: " + result.Reason + "; inputs: " + inputs + ")");
        if (reasonOrInput is null)
        {
            return;
        }

        Check.Contains(reasonOrInput, answer == ProbeAnswer.DoesNotHold ? inputs : result.Reason);
    }

    [Test]
    private static Task Impossible_requires_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("two lines", token => Expect(SpecProbes.ImpossibleAsync(
                    Source("fn f(a: Int) -> Int\n    requires a > 5\n    requires a < 3\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("one line", token => Expect(SpecProbes.ImpossibleAsync(
                    Source("fn f(a: Int) -> Int\n    requires a < a\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("a range rule against a line", token => Expect(SpecProbes.ImpossibleAsync(
                    Source(Small + "fn f(q: Small) -> Int\n    requires q > 10\n{\n    return q\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("three-way", token => Expect(SpecProbes.ImpossibleAsync(
                    Source("fn f(a: Int, b: Int, c: Int) -> Int\n    requires a < b\n    requires b < c\n    requires c < a\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("satisfiable lines give their inputs", token => Expect(SpecProbes.ImpossibleAsync(
                    Source("fn f(a: Int) -> Int\n    requires a > 5\n    requires a < 30\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.DoesNotHold, "a = ")),
                ("a range rule that fits the line", token => Expect(SpecProbes.ImpossibleAsync(
                    Source(Small + "fn f(q: Small) -> Int\n    requires q > 2\n{\n    return q\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.DoesNotHold, "q = 3")),
            ],
            cancellationToken);

    [Test]
    private static Task Says_nothing_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("a tautology", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("fn f(a: Int) -> Int\n    ensures result > 0 or result <= 0\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("result unused", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("fn f(a: Int) -> Int\n    requires a > 0\n    ensures a >= 0\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("the result type's own rule", token => Expect(SpecProbes.SaysNothingAsync(
                    Source(Small + "fn f(a: Small) -> Small\n    ensures result <= 3\n{\n    return a\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.Holds)),
                ("a promise that restricts the result", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("fn f(a: Int) -> Int\n    requires a < 100\n    ensures result > a\n{\n    return a + 1\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.DoesNotHold, "result = ")),
                ("an exact promise", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("fn f(a: Int) -> Int\n    requires a < 100\n    ensures result == a + 1\n{\n    return a + 1\n}\n"), "f", new SpecBudget(), token), ProbeAnswer.DoesNotHold, "result = ")),
            ],
            cancellationToken);

    [Test]
    private static Task Probe_edge_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("record result fields", async token =>
                {
                    var budget = new SpecBudget();
                    await Expect(SpecProbes.FieldSaysNothingAsync(Source(Tally), "tally", budget, "name", token), ProbeAnswer.Holds).ConfigureAwait(false);
                    await Expect(SpecProbes.FieldSaysNothingAsync(Source(Tally), "tally", budget, "count", token), ProbeAnswer.DoesNotHold, "count = -").ConfigureAwait(false);
                    await Expect(SpecProbes.FieldSaysNothingAsync(Source(Tally), "tally", budget, "size", token), ProbeAnswer.NotChecked, SpecProbes.NoSuchField).ConfigureAwait(false);
                    Check.True(budget.Used > 0 && budget.Used < budget.Limit, "the probes drew on one budget: " + budget.Used);
                }),
                ("choice result and a case", async token =>
                {
                    var budget = new SpecBudget();
                    await Expect(SpecProbes.SaysNothingAsync(Source(Light), "light", budget, token), ProbeAnswer.Holds).ConfigureAwait(false);
                    await Expect(SpecProbes.CaseSaysNothingAsync(Source(Tally), "tally", budget, "n == 0", token), ProbeAnswer.DoesNotHold, "result = ").ConfigureAwait(false);
                }),
                ("T? result, a candidate and a comparison", async token =>
                {
                    var budget = new SpecBudget();
                    await Expect(SpecProbes.SaysNothingAsync(Source(Half), "half", budget, token), ProbeAnswer.DoesNotHold, "result = ").ConfigureAwait(false);
                    await Expect(SpecProbes.CandidateHoldsAsync(Source(Half), "half", budget, "ensures result == None or result == Some(n / 2)", token), ProbeAnswer.Holds).ConfigureAwait(false);
                    await Expect(SpecProbes.CandidateHoldsAsync(Source(Half), "half", budget, "ensures result == None", token), ProbeAnswer.DoesNotHold, "n = ").ConfigureAwait(false);
                    await Expect(SpecProbes.CompareAsync(Source(Half), "half", budget, "ensures result == None or n >= 0", "n >= 0 or result == None", token), ProbeAnswer.Holds).ConfigureAwait(false);
                    await Expect(SpecProbes.CompareAsync(Source(Half), "half", budget, "ensures result == None", "ensures result == None or n >= 0", token), ProbeAnswer.DoesNotHold, "result = Some(").ConfigureAwait(false);
                }),
                ("a generic function", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("fn first<T>(values: List<T>) -> T?\n    ensures values.length > 0 or result == None\n{\n    if values.length == 0 {\n        return None\n    }\n    return Some(values[0])\n}\n"),
                    "first", new SpecBudget(), token), ProbeAnswer.NotChecked, SpecProbes.NotCheckedReason)),
                ("old(...) in a promise", token => Expect(SpecProbes.ImpossibleAsync(
                    Source("fn grow(mut items: List<Int>)\n    ensures items.length == old(items.length) + 1\n{\n    items.add(1)\n}\n"),
                    "grow", new SpecBudget(), token), ProbeAnswer.NotChecked, SpecProbes.NotCheckedReason)),
                ("async functions, lemmas and a spent budget", async token =>
                {
                    await Expect(SpecProbes.SaysNothingAsync(
                        Source("async fn later(a: Int) -> Int\n    ensures result == a\n{\n    return a\n}\n"), "later", new SpecBudget(), token), ProbeAnswer.NotChecked, SpecProbes.NotCheckedReason).ConfigureAwait(false);
                    await Expect(SpecProbes.ImpossibleAsync(
                        Source("lemma same(n: Int)\n    ensures n == n\n{\n}\n"), "same", new SpecBudget(), token), ProbeAnswer.NotChecked, SpecProbes.NotCheckedReason).ConfigureAwait(false);
                    await Expect(SpecProbes.ImpossibleAsync(
                        Source("fn f(a: Int) -> Int\n    requires a > 5\n    requires a < 3\n{\n    return a\n}\n"), "f", new SpecBudget(0), token), ProbeAnswer.NotChecked, SpecProbes.BudgetUsed).ConfigureAwait(false);
                }),
                ("keeper member function", token => Expect(SpecProbes.SaysNothingAsync(
                    Source("keeper Stock {\n    var on_hand: Int\n    invariant on_hand >= 0\n\n    fn left() -> Int\n        ensures result >= 0\n    {\n        return on_hand\n    }\n}\n"),
                    "Stock.left", new SpecBudget(), token), ProbeAnswer.NotChecked, SpecProbes.MemberNotChecked)),
            ],
            cancellationToken);
}
