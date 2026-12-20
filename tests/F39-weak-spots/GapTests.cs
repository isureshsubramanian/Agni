using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Foundation;

namespace Agni.Tests.WeakSpots;

internal static class GapTests
{
    private const string Shape = "choice Shape {\n    Circle(radius: Int)\n    Dot\n}\n\n";

    private const string Tally = "record Tally {\n    name: Text\n    count: Int\n}\n\n";

    private static SpecSource Source(string text) => new("gaps.agni", text);

    private static async Task ExpectGaps(string text, string function, CancellationToken cancellationToken, params string[] messages)
    {
        var budget = new SpecBudget();
        IReadOnlyList<SpecFinding> findings = await Gaps.FindAsync(Source(text), function, budget, cancellationToken).ConfigureAwait(false);
        string found = string.Join(" | ", findings.Select(static f => f.Kind + ": " + f.Message));
        Check.Equal(string.Join(" | ", messages), string.Join(" | ", findings.Select(static f => f.Message)), "gap messages (found: " + found + ")");
        foreach (SpecFinding finding in findings)
        {
            Check.Equal(function, finding.Function, "finding function");
            Check.True(finding.Id.StartsWith(function + "-" + finding.Kind + "-", StringComparison.Ordinal), "stable id: " + finding.Id);
            Check.Equal(finding.Message.Contains(" when ", StringComparison.Ordinal) ? Gaps.CaseGapKind : Gaps.FieldGapKind, finding.Kind, "finding kind");
        }

        Check.True(budget.Used > 0 || findings.Count == 0, "the probes drew on the run's budget");
    }

    private static string When(string shownCase) => Gaps.CaseMessage(shownCase);

    private static string About(string part) => Gaps.PartMessage(part);

    [Test]
    private static Task Input_case_gaps(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("empty list", async token =>
                {
                    string path = Path.Combine(Repo.Root, "tests", "F39-weak-spots", "Samples", "first-or-zero.agni");
                    string source = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                    await ExpectGaps(source, "first_or_zero", token, When("values.length == 0")).ConfigureAwait(false);
                }),
                ("empty text", token => ExpectGaps(
                    "fn size(name: Text) -> Int\n    ensures name.length == 0 or result == name.length\n{\n    return name.length\n}\n",
                    "size", token, When("name.length == 0"))),
                ("zero", token => ExpectGaps(
                    "fn flip(n: Int) -> Int\n    ensures n == 0 or result == 0 - n\n{\n    return 0 - n\n}\n",
                    "flip", token, When("n == 0"))),
                ("negative, and not when the requires lines rule it out", async token =>
                {
                    await ExpectGaps(
                        "fn floor_root(n: Int) -> Int\n    ensures n < 0 or result >= 0\n{\n    if n < 0 {\n        return n\n    }\n    return n\n}\n",
                        "floor_root", token, When("n < 0")).ConfigureAwait(false);
                    await ExpectGaps(
                        "fn kept(n: Int) -> Int\n    requires n >= 0\n    ensures n < 0 or result == n\n{\n    return n\n}\n",
                        "kept", token).ConfigureAwait(false);
                }),
                ("None", token => ExpectGaps(
                    "fn or_zero(p: Int?) -> Int\n    ensures p == None or p == Some(result)\n{\n"
                    + "    return match p {\n        Some(x) => x\n        None => 0\n    }\n}\n",
                    "or_zero", token, When("p == None"))),
                ("each choice case", async token =>
                {
                    await ExpectGaps(
                        Shape + "fn width(s: Shape) -> Int\n    ensures s == Dot or result >= 0\n{\n    return 1\n}\n",
                        "width", token, When("s == Dot")).ConfigureAwait(false);
                    await ExpectGaps(
                        Shape + "fn width(s: Shape) -> Int\n    ensures s != Dot or result == 0\n{\n    return 0\n}\n",
                        "width", token, When("s == Circle(radius: _)")).ConfigureAwait(false);
                }),
                ("Err", token => ExpectGaps(
                    "fn good(r: Result<Int, Text>) -> Int\n    ensures r != Ok(0) or result == 1\n{\n    return 1\n}\n",
                    "good", token, When("r == Err(_)"))),
                ("at most 8 cases, in the listed order", token =>
                {
                    IReadOnlyList<GapCase> cases = Gaps.Cases(
                        Source(Shape + "fn many(a: Int, b: Int, c: Int, xs: List<Int>, t: Text, p: Int?, s: Shape, r: Result<Int, Text>) -> Int\n    ensures result == a\n{\n    return a\n}\n"),
                        "many");
                    Check.Equal(
                        "a == 0 | b == 0 | c == 0 | a < 0 | b < 0 | c < 0 | xs.length == 0 | t.length == 0",
                        string.Join(" | ", cases.Select(static c => c.Shown)),
                        "the first 8 cases");
                    IReadOnlyList<GapCase> late = Gaps.Cases(
                        Source(Shape + "fn few(p: Int?, s: Shape, r: Result<Int, Text>) -> Int\n    ensures result == 0\n{\n    return 0\n}\n"),
                        "few");
                    Check.Equal(
                        "p == None | s == Circle(radius: _) | s == Dot | r == Err(_)",
                        string.Join(" | ", late.Select(static c => c.Shown)),
                        "None, the choice cases and Err");
                    return Task.CompletedTask;
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Result_part_gaps(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("record fields", token => ExpectGaps(
                    Tally + "fn tally(n: Int) -> Tally\n    requires n >= 0\n    ensures result.count == n\n{\n    return Tally(name: \"t\", count: n)\n}\n",
                    "tally", token, About(Gaps.FieldPart("name")))),
                ("list length", token => ExpectGaps(
                    "fn positives(n: Int) -> List<Int>\n    requires n > 0\n    ensures forall v in result: v == n\n{\n    return [n]\n}\n",
                    "positives", token, About(Gaps.LengthPart))),
                ("list items", token => ExpectGaps(
                    "fn copy(values: List<Int>) -> List<Int>\n    requires values.length > 0\n    ensures result.length == values.length\n{\n    return values\n}\n",
                    "copy", token, About(Gaps.ItemsPart))),
                ("a promise no result can keep gives no part gap", token => ExpectGaps(
                    Tally + "fn never(n: Int) -> Tally\n    requires n > 0\n    ensures result.count > 0 and result.count < 0\n{\n    return Tally(name: \"t\", count: n)\n}\n",
                    "never", token)),
            ],
            cancellationToken);

    [Test]
    private static Task Complete_promises_give_no_finding(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("an exact whole-number promise", token => ExpectGaps(
                    "fn next(n: Int) -> Int\n    requires n < 1000\n    ensures result == n + 1\n{\n    return n + 1\n}\n",
                    "next", token)),
                ("every record field promised", token => ExpectGaps(
                    Tally + "fn named(n: Int) -> Tally\n    ensures result.count == n\n    ensures result.name == \"t\"\n{\n    return Tally(name: \"t\", count: n)\n}\n",
                    "named", token)),
                ("every input case promised", token => ExpectGaps(
                    Shape + "fn width(s: Shape, p: Int?) -> Int\n    ensures result == 0\n{\n    return 0\n}\n",
                    "width", token)),
                ("a list promise holding the same items", token => ExpectGaps(
                    "fn keep(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    return values\n}\n",
                    "keep", token)),
                ("wrong versions: an exact whole number", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("", "() -> Int", "4", token)),
                ("wrong versions: an exact text", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("", "() -> Text", "\"yes\"", token)),
                ("wrong versions: an exact truth value", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("", "() -> Bool", "true", token)),
                ("wrong versions: an exact list", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("", "() -> List<Int>", "[4]", token)),
                ("wrong versions: an exact optional value", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("", "() -> Int?", "Some(4)", token)),
                ("wrong versions: an exact choice case", token => WrongVersionTests.ExpectEveryVersionCaughtAsync("choice Color { Red, Blue }\n", "() -> Color", "Blue", token)),
            ],
            cancellationToken);
}
