namespace Agni.SpecQuality;

public sealed record SpecFinding(
    string Id,
    string Function,
    string Kind,
    string Message,
    string? Suggestion,
    IReadOnlyList<(string Name, string Value)> Inputs);
