namespace Agni.Cli;

internal sealed record AdvisorySnapshot(DateTimeOffset CheckedAt, PackageAdvisory[] Advisories,
    Dictionary<string, string[]> AvailableVersions);
