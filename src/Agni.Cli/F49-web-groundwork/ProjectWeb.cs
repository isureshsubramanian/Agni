namespace Agni.Cli;

public sealed record ProjectWeb(IReadOnlyList<string> Calls, IReadOnlyList<string> Redirects, IReadOnlyList<string> OtherSites);
