namespace Agni.Cli;

internal sealed record PackageApproval(string Name, string Version, string Hash, string ApprovedBy,
    DateTimeOffset ApprovedAt, DateTimeOffset? PublishedAt, UrgentPackageApproval? Urgent);
