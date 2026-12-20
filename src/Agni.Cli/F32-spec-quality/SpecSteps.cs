using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record WrongVersionOutcome(int Tried, int Caught, IReadOnlyList<SpecFinding> Findings)
{
    public static readonly WrongVersionOutcome NotTried = new(0, 0, []);
}

internal static class SpecSteps
{
    public static async Task<WrongVersionOutcome> WrongVersionsAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        WrongVersionReport report = await WrongVersions.InspectAsync(source, function, budget, cancellationToken).ConfigureAwait(false);
        return new WrongVersionOutcome(report.Score.Tried, report.Score.Caught, report.Findings);
    }

    public static Task<IReadOnlyList<SpecFinding>> GapsAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken) =>
        Gaps.FindAsync(source, function, budget, cancellationToken);

    public static Task<SpecFinding> SuggestAsync(SpecSource source, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken) =>
        Suggestions.SuggestAsync(source, finding, budget, cancellationToken);

    public static Task<IReadOnlySet<string>> MarkedSeenAsync(
        SpecSource source, SyntaxTree tree, CheckedFile checkedFile, IReadOnlyList<SpecFinding> findings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SeenFindings.SeenIdsAsync(source.Path, tree, checkedFile, findings, cancellationToken);
    }
}
