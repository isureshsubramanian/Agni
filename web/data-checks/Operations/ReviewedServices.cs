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
    private readonly ApprovedActions approved;

    private ReviewedServices(ReviewedOperations operations, ApprovedActions approved)
    {
        this.approved = approved;
        OperationPlan plan = approved.Operations!;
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
        return check.Approved?.Operations is null ? null : new(operations, check.Approved);
    }

    public ReviewedServiceEndpoint? Connect(IReadOnlyDictionary<string, PrivateFiles> fileHandlers,
        IReadOnlyDictionary<string, PrivateChange> changeHandlers, IReadOnlyDictionary<string, ReviewedCall>? callHandlers = null)
    {
        ArgumentNullException.ThrowIfNull(fileHandlers);
        ArgumentNullException.ThrowIfNull(changeHandlers);
        if (files.Count != fileHandlers.Count || changes.Count != changeHandlers.Count)
        {
            return null;
        }

        HashSet<string> required = new((approved.Operations?.CallRoutes ?? []).SelectMany(static route => route.Calls), StringComparer.Ordinal);
        if (required.Count != (callHandlers?.Count ?? 0))
        {
            return null;
        }

        Dictionary<string, ReviewedCall> clients = new(StringComparer.Ordinal);
        if (callHandlers is not null)
        {
            foreach (var (name, client) in callHandlers)
            {
                if (client is null || !required.Remove(name) || !client.Matches(calls[name], operations.History))
                {
                    return null;
                }

                clients.Add(name, client);
            }
        }

        Dictionary<string, ReviewedFileService> storage = new(StringComparer.Ordinal);
        Dictionary<string, ReviewedRequestService> requests = new(StringComparer.Ordinal);
        foreach (var (name, config) in fileHandlers)
        {
            if (config is null || Files(name, config.WebRoot, config.Storage, config.Scan, config.Authorize) is not { } service
                || !storage.TryAdd(name, service))
            {
                return null;
            }
        }

        foreach (var (name, config) in changeHandlers)
        {
            if (config is null || Change(name, config.Protection, config.Check, config.Apply) is not { } service
                || !requests.TryAdd(name, service))
            {
                return null;
            }
        }

        return required.Count == 0 && storage.Count == files.Count && requests.Count == changes.Count
            ? new(approved, operations.Store.Provider, storage, requests, clients) : null;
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
