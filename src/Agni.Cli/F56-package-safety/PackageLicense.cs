namespace Agni.Cli;

internal sealed record PackageLicense(string Name, bool Expression = false, string? Text = null, string? Url = null);
