namespace Agni.Cli;

internal sealed record UrgentPackageApproval(string ApprovedBy, DateTimeOffset ApprovedAt, string Reason);
