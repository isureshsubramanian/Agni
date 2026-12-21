using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.WeakSpots;

internal static class WrongVersionTests
{
    [Test]
    private static async Task Weak_promises_show_wrong_versions_and_first_difference(CancellationToken cancellationToken)
    {
        (string Prefix, string Header, string Body, string Replacement, string Actual, string Wrong)[] rows =
        [
            ("", "() -> Int", "return 4", "return 0", "4", "0"),
            ("", "() -> Bool", "return true", "return false", "true", "false"),
            ("", "() -> Text", "return \"hello\"", "return \"\"", "\"hello\"", "\"\""),
            ("", "() -> List<Int>", "return [4]", "return []", "[4]", "[]"),
            ("", "() -> Int?", "return Some(4)", "return None", "Some(4)", "None"),
            ("choice Color { Red, Blue }\n", "() -> Color", "return Blue", "return Red", "Blue", "Red"),
            ("choice Shape { Circle(radius: Int), Dot }\n", "() -> Shape", "return Dot", "Circle", "Dot", "Circle(radius: 0)"),
            ("", "(x: Int) -> Int\nrequires x == 4", "return x + 1", "return x", "5", "4"),
        ];
        foreach (var row in rows)
        {
            WrongVersionReport report = await InspectAsync(row.Prefix + $"fn sample{row.Header}\nensures true\n{{\n{row.Body}\n}}\n", cancellationToken).ConfigureAwait(false);
            WrongVersion version = report.Versions.First(v => v.Body.Contains(row.Replacement, StringComparison.Ordinal));
            Check.Equal(row.Actual, version.ActualResult, row.Header);
            Check.Equal(row.Wrong, version.ReplacementResult, row.Header);
            Check.Equal(WrongVersionVerdict.Proved, version.Verdict, row.Header);
            if (row.Header.Contains("x:", StringComparison.Ordinal))
            {
                Check.Equal(("x", "4"), version.Inputs.Single(), "concrete argument");
            }
        }
    }

    [Test]
    private static async Task Equivalent_replacements_are_dropped(CancellationToken cancellationToken)
    {
        (string Header, string Body, string Actual, string Equivalent)[] rows =
        [
            ("() -> Int", "return 0", "0", "return 1 - 1"),
            ("(x: Int) -> Int\nrequires x == 4", "return 4", "4", "return x"),
            ("(x: Int) -> Int\nrequires x == 4", "return x", "4", "return 4"),
        ];
        foreach (var row in rows)
        {
            WrongVersionReport report = await InspectAsync(Source(row.Header, "true", row.Body), cancellationToken).ConfigureAwait(false);
            Check.True(report.Versions.All(v => v.ActualResult == row.Actual
                && v.ActualResult != v.ReplacementResult && !v.Body.Contains(row.Equivalent, StringComparison.Ordinal)), row.Header);
        }
    }

    internal static async Task ExpectEveryVersionCaughtAsync(string prefix, string header, string result, CancellationToken cancellationToken)
    {
        WrongVersionReport report = await InspectAsync(prefix + Source(header, "result == " + result, "return " + result), cancellationToken).ConfigureAwait(false);
        Check.True(report.Score.Tried > 0, header);
        Check.Equal(report.Score.Tried, report.Score.Caught, header);
        Check.Equal(0, report.Findings.Count, header);
    }

    [Test]
    private static async Task Tested_only_versions_are_marked_not_proved(CancellationToken cancellationToken)
    {
        (string Source, string Name)[] rows =
        [
            (Source("(m: Map<Text, Int>) -> Int", "m.length >= 0", "return 4"), "sample"),
            ("record Box {\n    size: Int\n    fn sample(m: Map<Text, Int>) -> Int\n        ensures result + m.length >= -1\n    {\n        return 4\n    }\n}\n", "Box.sample"),
            ("keeper Stock {\n    var size: Int\n    invariant size >= 0\n    fn sample(m: Map<Text, Int>) -> Int\n        ensures result + m.length >= -1\n    {\n        return 4\n    }\n}\n", "Stock.sample"),
        ];
        foreach ((string source, string name) in rows)
        {
            WrongVersionReport report = await InspectAsync(source, cancellationToken, name: name).ConfigureAwait(false);
            Check.True(report.Findings.Any(static f => f.Message.Contains("not proved", StringComparison.Ordinal)), name);
        }
    }

    [Test]
    private static async Task Catalogue_and_file_budget_are_deterministic(CancellationToken cancellationToken)
    {
        const string header = "(a: Int, b: Int, c: Int, d: Int, e: Int, f: Int, g: Int, h: Int) -> Int";
        string source = Source(header, "true", "return 4");
        foreach (long units in new[] { SpecBudget.DefaultLimit, 1L })
        {
            var budget = new SpecBudget(units);
            WrongVersionReport first = await InspectAsync(source, cancellationToken, budget).ConfigureAwait(false);
            WrongVersionReport second = await InspectAsync(source, cancellationToken, new SpecBudget(units)).ConfigureAwait(false);
            Check.Equal(first.Score, second.Score, "repeat score");
            Check.Equal(first.Reason, second.Reason, "repeat reason");
            Check.True(first.Findings.Select(static f => f.Message).SequenceEqual(second.Findings.Select(static f => f.Message)), "repeat witnesses");
            Check.Equal(units == 1 ? 0 : WrongVersions.Limit, first.Score.Tried, "catalogue cap");
            if (units == 1)
            {
                Check.Equal(0L, budget.Remaining, "used work");
                Check.True(first.Reason?.Contains("budget", StringComparison.Ordinal) == true, "budget reason");
            }
        }
    }

    private static string Source(string header, string promise, string body) =>
        $"fn sample{header}\nensures {promise}\n{{\n{body}\n}}\n";

    private static async Task<WrongVersionReport> InspectAsync(string source, CancellationToken cancellationToken, SpecBudget? budget = null, string name = "sample")
    {
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("sample.agni", source)));
        Check.True(!file.HasErrors, string.Join("\n", file.AllDiagnostics.Select(static d => d.Message)));
        return await WrongVersions.InspectAsync(new SpecSource("sample.agni", source), name, budget ?? new SpecBudget(), cancellationToken).ConfigureAwait(false);
    }
}
