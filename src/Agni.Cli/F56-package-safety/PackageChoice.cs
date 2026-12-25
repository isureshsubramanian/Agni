namespace Agni.Cli;

internal sealed record PackageChoice(string? Version, IReadOnlyList<string> PassedOver, IReadOnlyList<string> Problems);
