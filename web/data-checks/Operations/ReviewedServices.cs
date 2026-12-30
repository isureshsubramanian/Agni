using System.Collections.Frozen;
using System.Net;
using AgniWeb.Front;
using Microsoft.AspNetCore.DataProtection;

namespace AgniWeb.Data.Checks;

public sealed class ReviewedServices
{
    private readonly FrozenDictionary<string, FileOperations> files;
    private readonly FrozenDictionary<string, SavedChange> changes;
    private readonly FrozenDictionary<string, CallPolicy> calls;
    private readonly ReviewedOperations operations;

    private ReviewedServices(ReviewedOperations operations, OperationPlan plan)
    {
        this.operations = operations;
        files = plan.Files.ToFrozenDictionary(static file => file.Name, StringComparer.Ordinal);
        changes = plan.Changes.ToFrozenDictionary(static change => change.Name, StringComparer.Ordinal);
        calls = plan.Calls.ToFrozenDictionary(static call => call.Name, StringComparer.Ordinal);
    }

    public static async Task<ReviewedServices?> OpenAsync(ReviewedOperations operations, Site site,
        string permissionFolder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionFolder);
        if (site.Declarations.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return null;
        }

        var check = await ApprovedActions.CheckAsync(site, new Settings(), permissionFolder,
            TextWriter.Null, TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        return check.Approved?.Operations is { } plan ? new(operations, plan) : null;
    }

    public ReviewedFileService? Files(string name, string webRoot, IPrivateObjects storage, ScanFileAsync scan,
        AuthorizedOwnerAsync authorize) =>
        files.TryGetValue(name, out var entry)
            ? ReviewedFileService.Open(operations, new(entry.Upload, entry.Read, entry.Remove, entry.Kind,
                entry.MaximumBytes, entry.MaximumPixels), webRoot, storage, scan, authorize)
            : null;

    public ReviewedRequestService? Change(string name, IDataProtectionProvider protection, CheckChangeAsync check, ApplyChangeAsync apply) =>
        changes.TryGetValue(name, out var entry)
            ? ReviewedRequestService.Open(operations, entry.Operation, entry.Address,
                TimeSpan.FromTicks(checked(entry.RetentionMs * TimeSpan.TicksPerMillisecond)), entry.MaximumAnswerBytes,
                protection, check, apply)
            : null;

    public ReviewedCall? Call(string name, CallLimits limits, Func<IPAddress, bool> approvedNetwork) =>
        calls.TryGetValue(name, out var entry)
            ? ReviewedCall.Open(entry, entry, limits, approvedNetwork, operations.History)
            : null;
}
