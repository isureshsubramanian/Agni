using System.Text.Json;
using Agni.Cli;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Tooling;

namespace Agni.Tests.SpecQuality;

internal static class SuggestionTests
{
    private const string ThreeRequires =
        "fn clash(a: Int, b: Int) -> Int\n    requires a > 5\n    requires b > 0\n    requires a < 3\n    ensures result == a\n{\n    return a\n}\n";

    private const string EmptyPromise =
        "fn empty_promise(x: Int) -> Int\n    requires x >= 0\n    ensures x >= 0\n{\n    return x\n}\nfn caller() -> Int { return empty_promise(0) }\n";

    private static SpecSource Source(string text) => new("suggest.agni", text);

    private static async Task<string?> SuggestedAsync(string text, string function, string kind, string message, (string, string)[] inputs, CancellationToken cancellationToken)
    {
        var finding = new SpecFinding(function + "-" + kind + "-0000", function, kind, message, null, [.. inputs]);
        SpecFinding suggested = await Suggestions.SuggestAsync(Source(text), finding, new SpecBudget(), cancellationToken).ConfigureAwait(false);
        Check.Equal(finding with { Suggestion = suggested.Suggestion }, suggested, "only the suggestion changes");
        return suggested.Suggestion;
    }

    private static async Task<JsonElement[]> SpecFindingsAsync(string text, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f32-suggestions");
        string path = await kit.WriteAsync("spec.agni", text, cancellationToken).ConfigureAwait(false);
        using var output = new StringWriter();
        using var error = new StringWriter();
        using IDisposable models = SpecModels.UseOnly([]);
        int code = await AgniCommandLine.RunAsync(["spec", path, "--json"], output, error, cancellationToken).ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, code, "exit code: " + error);
        using JsonDocument doc = JsonDocument.Parse(output.ToString());
        return [.. doc.RootElement.GetProperty("findings").EnumerateArray().Select(static f => f.Clone())];
    }

    [Test]
    private static Task Every_finding_kind_carries_a_suggestion(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("impossible requires: the smallest conflicting set, never a change", static async token =>
                {
                    JsonElement[] findings = await SpecFindingsAsync(ThreeRequires, token).ConfigureAwait(false);
                    JsonElement impossible = findings.Single(static f => f.GetProperty("kind").GetString() == "impossible-requires");
                    Check.Equal(
                        Suggestions.ConflictAdvice + "requires a > 5; requires a < 3",
                        impossible.GetProperty("suggestion").GetString(),
                        "suggestion");
                }),
                ("says nothing: a checked stronger promise", static async token =>
                {
                    JsonElement[] findings = await SpecFindingsAsync(EmptyPromise, token).ConfigureAwait(false);
                    JsonElement weak = findings.Single(static f => f.GetProperty("kind").GetString() == "says-nothing");
                    Check.Equal("ensures result == x", weak.GetProperty("suggestion").GetString(), "suggestion");
                }),
                ("wrong version", static async token => Check.Equal(
                    "ensures result == x + 1",
                    await SuggestedAsync(
                        "fn step(x: Int) -> Int\n    requires x < 100\n    ensures result > x\n{\n    return x + 1\n}\nfn caller() -> Int { return step(0) }\n",
                        "step", "wrong-version", "step: a wrong version keeps the promise.", [("x", "0"), ("result", "5")], token).ConfigureAwait(false),
                    "suggestion")),
                ("case gap", static async token => Check.Equal(
                    "ensures result == n",
                    await SuggestedAsync(
                        "fn flip(n: Int) -> Int\n    ensures n == 0 or result == n\n{\n    return n\n}\n",
                        "flip", Gaps.CaseGapKind, Gaps.CaseMessage("n == 0"), [], token).ConfigureAwait(false),
                    "suggestion")),
                ("field gap", static async token => Check.Equal(
                    "ensures result == Tally(name: \"t\", count: n)",
                    await SuggestedAsync(
                        "record Tally {\n    name: Text\n    count: Int\n}\n\nfn tally(n: Int) -> Tally\n    ensures result.count == n\n{\n    return Tally(name: \"t\", count: n)\n}\n",
                        "tally", Gaps.FieldGapKind, Gaps.PartMessage(Gaps.FieldPart("name")), [], token).ConfigureAwait(false),
                    "suggestion")),
                ("a call with requires would make verify fail", static async token =>
                {
                    const string text = """
                        fn price(n: Int) -> Int
                            requires n >= 0
                        {
                            return n
                        }

                        fn total(n: Int) -> Int
                            requires n >= 0
                            ensures n >= 0
                        {
                            return price(n)
                        }

                        fn caller() -> Int { return total(0) }
                        """;
                    Check.Equal(Suggestions.Fallback,
                        await SuggestedAsync(text, "total", Suggestions.SaysNothingKind, "", [], token).ConfigureAwait(false),
                        "the call with requires must not become a promise");
                }),
                ("read-back and second opinion keep their own advice", static async token =>
                {
                    const string text = "fn inc(n: Int) -> Int\n    requires n < 100\n    ensures result == n + 1\n{\n    return n + 1\n}\n";
                    var readBack = new SpecFinding("inc-read-back-0000", "inc", ReadBack.Kind, "inc: the promise may not say what the intent line says", ReadBack.Advice, []);
                    var opinion = new SpecFinding("inc-second-opinion-0000", "inc", SecondOpinion.FindingKind, "inc: the second opinion differs", SecondOpinion.DifferSuggestion, [("n", "0")]);
                    Check.Equal(readBack, await Suggestions.SuggestAsync(Source(text), readBack, new SpecBudget(), token).ConfigureAwait(false), "read-back unchanged");
                    Check.Equal(opinion, await Suggestions.SuggestAsync(Source(text), opinion, new SpecBudget(), token).ConfigureAwait(false), "second opinion unchanged");
                }),
            ],
            cancellationToken);
}
