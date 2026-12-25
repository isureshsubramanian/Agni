namespace Agni.Cli;

internal sealed record PackageAdvisory(string Name, string Url, int Severity, string Versions);
