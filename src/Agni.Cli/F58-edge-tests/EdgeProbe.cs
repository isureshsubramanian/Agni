using Agni.Web;

namespace Agni.Cli;

internal sealed record EdgeProbe(string Route, string Name, EdgeCase Case)
{
    public string Note { get; init; } = string.Empty;

    public string Paste { get; init; } = string.Empty;

    public bool IsAccess { get; init; }
}

internal sealed record EdgeSkip(string Route, string Name, string Reason);

internal sealed record EdgePlanned(IReadOnlyList<EdgeProbe> Probes, IReadOnlyList<EdgeSkip> Skips, IReadOnlyList<string> Routes)
{
    public IReadOnlyList<string> Functions { get; init; } = [];
}
