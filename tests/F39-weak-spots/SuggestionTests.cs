using Agni.SpecQuality;
using Agni.TestRunner;

namespace Agni.Tests.WeakSpots;

internal static class SuggestionTests
{
    private const string Step = "fn step(x: Int) -> Int\n    requires x < 100\n    ensures result > x\n{\n    return x + 1\n}\nfn caller() -> Int { return step(0) }\n";

    private const string Bigger =
        "fn bigger(a: Int, b: Int) -> Int\n    ensures result >= a\n{\n    if a > b {\n        return a\n    }\n    return b\n}\n";

    private const string FirstOrZero =
        "fn first_or_zero(values: List<Int>) -> Int\n    ensures values.length == 0 or exists v in values: v == result\n{\n"
        + "    if values.length == 0 {\n        return 0\n    }\n    return values[0]\n}\n";

    private const string Pick =
        "fn pick(n: Int) -> Int\n    ensures n == 0 or result == 7\n{\n    if n == 0 {\n        return 42\n    }\n    return 7\n}\n";

    private const string Good = "fn good(r: Result<Int, Text>) -> Int\n    ensures r != Ok(0) or result == 1\n{\n    return 1\n}\n";

    private const string Tally =
        "record Tally {\n    name: Text\n    count: Int\n}\n\nfn tally(n: Int) -> Tally\n    ensures result.count == n\n{\n    return Tally(name: \"t\", count: n)\n}\n";

    private const string Capped =
        "fn capped(x: Int) -> Int\n    requires x >= 0\n    ensures result >= 0\n{\n    if x > 5 {\n        return x\n    }\n    return 0\n}\n";

    private static SpecSource Source(string text) => new("suggest.agni", text);

    private static async Task<string?> SuggestAsync(string text, string function, string kind, string message, (string, string)[] inputs, CancellationToken cancellationToken)
    {
        var budget = new SpecBudget();
        SpecFinding finding = await Suggestions.SuggestAsync(
            Source(text),
            new SpecFinding(function + "-" + kind + "-0000", function, kind, message, null, [.. inputs]),
            budget,
            cancellationToken).ConfigureAwait(false);
        Check.True(budget.Used > 0 || finding.Suggestion == Suggestions.Fallback, "the checks drew on the run's budget");
        return finding.Suggestion;
    }

    private static async Task<string> ExpectProvedAsync(string text, string function, string kind, string message, (string, string)[] inputs, string expected, CancellationToken cancellationToken)
    {
        string? suggestion = await SuggestAsync(text, function, kind, message, inputs, cancellationToken).ConfigureAwait(false);
        Check.Equal("ensures " + expected, suggestion, "suggestion");
        ProbeResult holds = await SpecProbes.CandidateHoldsAsync(Source(text), function, new SpecBudget(), expected, cancellationToken).ConfigureAwait(false);
        Check.Equal(ProbeAnswer.Holds, holds.Answer, "Proved for the real code: " + holds.Reason);
        return expected;
    }

    private static async Task ExpectRulesOutAsync(string text, string header, string pins, string wrongResult, string line, CancellationToken cancellationToken)
    {
        string wrong = text + "\nfn wrong_version" + header + "\n" + pins + "\n{\n    return " + wrongResult + "\n}\n";
        ProbeResult result = await SpecProbes.CandidateHoldsAsync(Source(wrong), "wrong_version", new SpecBudget(), line, cancellationToken).ConfigureAwait(false);
        Check.Equal(ProbeAnswer.DoesNotHold, result.Answer, "the wrong version breaks the suggestion: " + result.Reason);
    }

    private static async Task ExpectCaseClosedAsync(string text, string function, string caseText, string line, CancellationToken cancellationToken)
    {
        string stronger = text.Replace("\n{\n", "\n    ensures " + line + "\n{\n", StringComparison.Ordinal);
        ProbeResult result = await SpecProbes.CaseSaysNothingAsync(Source(stronger), function, new SpecBudget(), caseText, cancellationToken).ConfigureAwait(false);
        Check.Equal(ProbeAnswer.DoesNotHold, result.Answer, "the case is no longer a gap: " + result.Reason);
    }

    [Test]
    private static Task Suggested_promise_is_proved_and_rules_out_the_wrong_version(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("the one returned expression", static async token =>
                {
                    string line = await ExpectProvedAsync(Step, "step", "wrong-version", "step: a wrong version keeps the promise.", [("x", "0"), ("result", "5")], "result == x + 1", token).ConfigureAwait(false);
                    await ExpectRulesOutAsync(Step, "(x: Int) -> Int", "    requires x < 100\n    requires x == 0", "5", line, token).ConfigureAwait(false);
                }),
                ("a relation that holds but keeps the wrong version is skipped", static async token =>
                {
                    string line = await ExpectProvedAsync(Bigger, "bigger", "wrong-version", "bigger: a wrong version keeps the promise.", [("a", "0"), ("b", "3"), ("result", "0")], "result >= b", token).ConfigureAwait(false);
                    await ExpectRulesOutAsync(Bigger, "(a: Int, b: Int) -> Int", "    requires a == 0\n    requires b == 3", "0", line, token).ConfigureAwait(false);
                    ProbeResult kept = await SpecProbes.CandidateHoldsAsync(Source(Bigger), "bigger", new SpecBudget(), "result >= a", token).ConfigureAwait(false);
                    Check.Equal(ProbeAnswer.Holds, kept.Answer, "result >= a holds too, but the wrong version keeps it");
                }),
                ("the value the code gives in an empty-list case", static async token =>
                {
                    string line = await ExpectProvedAsync(FirstOrZero, "first_or_zero", Gaps.CaseGapKind, Gaps.CaseMessage("values.length == 0"), [], "not (values.length == 0) or result == 0", token).ConfigureAwait(false);
                    await ExpectCaseClosedAsync(FirstOrZero, "first_or_zero", "values.length == 0", line, token).ConfigureAwait(false);
                }),
                ("the value the code gives at zero", static async token =>
                {
                    string line = await ExpectProvedAsync(Pick, "pick", Gaps.CaseGapKind, Gaps.CaseMessage("n == 0"), [], "not (n == 0) or result == 42", token).ConfigureAwait(false);
                    await ExpectCaseClosedAsync(Pick, "pick", "n == 0", line, token).ConfigureAwait(false);
                }),
                ("an Err case closed by the returned value", static token =>
                    ExpectProvedAsync(Good, "good", Gaps.CaseGapKind, Gaps.CaseMessage("r == Err(_)"), [], "result == 1", token)),
                ("a record field closed by the whole result", static token =>
                    ExpectProvedAsync(Tally, "tally", Gaps.FieldGapKind, Gaps.PartMessage(Gaps.FieldPart("name")), [], "result == Tally(name: \"t\", count: n)", token)),
            ],
            cancellationToken);

    [Test]
    private static Task No_suggestion_found_gives_the_fallback_advice(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("every candidate that holds keeps the wrong version", static async token => Check.Equal(
                    Suggestions.Fallback,
                    await SuggestAsync(Capped, "capped", "wrong-version", "capped: a wrong version keeps the promise.", [("x", "1"), ("result", "1")], token).ConfigureAwait(false),
                    "suggestion")),
                ("a wrong version without its result cannot be ruled out", static async token => Check.Equal(
                    Suggestions.Fallback,
                    await SuggestAsync(Step, "step", "wrong-version", "step: a wrong version keeps the promise.", [("x", "0")], token).ConfigureAwait(false),
                    "suggestion")),
            ],
            cancellationToken);
}
