namespace Agni.Cli;

internal sealed record PackageSafetyResult(string[] Problems, string[] Notices, PackageApproval[] Approvals,
    PackagePart[] Parts);
