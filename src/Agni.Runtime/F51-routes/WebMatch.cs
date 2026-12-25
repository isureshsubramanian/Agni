namespace Agni.Runtime;

public sealed record WebMatch(WebMatchOutcome Outcome, WebRoute? Route, IReadOnlyList<string> Values, IReadOnlyList<string> Allowed)
{
    public static WebMatch NotFound { get; } = new(WebMatchOutcome.NotFound, null, [], []);

    public int Number => Route?.Number ?? -1;
}
