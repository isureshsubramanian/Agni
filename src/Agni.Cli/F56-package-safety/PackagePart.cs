namespace Agni.Cli;

internal sealed record PackagePart(RestoredPackage Package, PackageLicense License, IReadOnlyList<string> BuildFiles);
