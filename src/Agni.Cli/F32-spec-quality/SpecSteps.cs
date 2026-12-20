using Agni.SpecQuality;

namespace Agni.Cli;

internal sealed record WrongVersionScore(int Tried, int Caught, IReadOnlyList<SpecFinding> Findings)
{
    public static readonly WrongVersionScore NotTried = new(0, 0, []);
}

internal static class SpecSteps
{
    public static Task<WrongVersionScore> WrongVersionsAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(WrongVersionScore.NotTried);
    }

    public static Task<IReadOnlyList<SpecFinding>> GapsAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<SpecFinding>>([]);
    }

    public static Task<SpecFinding> SuggestAsync(SpecSource source, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(finding);
    }

    public static Task<IReadOnlySet<string>> MarkedSeenAsync(SpecSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
    }
}
