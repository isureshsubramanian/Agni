using Agni.SpecQuality;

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
}
