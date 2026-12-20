using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.SpecQuality;

internal static class WrongVersionScoreTests
{
    [Test]
    private static async Task Weak_partial_and_strong_promises_get_the_expected_scores(CancellationToken cancellationToken)
    {
        (string Ensures, string Score)[] rows =
        [
            ("true", "caught 0 of 5 wrong versions (weak)"),
            ("result >= 0", "caught 1 of 5 wrong versions (weak)"),
            ("result >= 0 and result <= 4", "caught 2 of 5 wrong versions (weak)"),
            ("result >= 3", "caught 3 of 5 wrong versions (fair)"),
            ("result == 4", "caught 5 of 5 wrong versions (strong)"),
        ];
        foreach ((string ensures, string score) in rows)
        {
            string source = $"fn sample() -> Int\nensures {ensures}\n{{\nreturn 4\n}}\n";
            CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("sample.agni", source)));
            Check.True(!file.HasErrors, ensures);
            WrongVersionReport report = await WrongVersions.InspectAsync(new SpecSource("sample.agni", source), "sample", new SpecBudget(), cancellationToken).ConfigureAwait(false);
            Check.Equal(score, report.Score.Text, ensures);
        }
    }
}
