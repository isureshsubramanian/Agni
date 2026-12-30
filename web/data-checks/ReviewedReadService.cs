using System.Collections.Frozen;
using System.Data.Common;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public delegate Task<string?> ReadRecordAsync(string command, IReadOnlyList<object> values, CancellationToken cancellationToken);

public sealed class ReviewedReadService
{
    private readonly ReadNotice ready;
    private readonly DataEndpoint endpoint;

    private delegate Task<string[]?> FetchAsync(CheckedOperation operation, long? actor, long limit, IReadOnlyList<object> values, CancellationToken cancellationToken);

    private ReviewedReadService(string rulesId, CommandCatalog catalog, FetchAsync read, VerifyGuestAsync? verify)
    {
        ready = new(rulesId, catalog.Ids) { CanStop = true };
        endpoint = new(catalog.Operations.Values.Select(operation => operation.Bind(verify, async (actor, limit, values, _, stop) =>
        {
            try
            {
                return await read(operation, actor, limit, values, stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is DbException or InvalidDataException or IOException or InvalidCastException)
            {
                stop.ThrowIfCancellationRequested();
                return null;
            }
        })));
    }

    public static Task<ReviewedReadService?> OpenDatabaseAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        CancellationToken cancellationToken) =>
        OpenDatabaseAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, null, cancellationToken);

    public static Task<ReviewedReadService?> OpenDatabaseAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        VerifyGuestAsync? verify, CancellationToken cancellationToken) =>
        DatabaseAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, null, verify, cancellationToken);

    public static Task<ReviewedReadService?> OpenProtectedDatabaseAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        FieldProtection protection, VerifyGuestAsync? verify, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protection);
        return DatabaseAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, protection, verify, cancellationToken);
    }

    private static Task<ReviewedReadService?> DatabaseAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        FieldProtection? protection, VerifyGuestAsync? verify, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(policies);
        var expected = policies.ToFrozenDictionary(StringComparer.Ordinal);
        return CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, (catalog, approved) =>
            DatabaseCommands.Covers(catalog, expected) && protection?.Fits(approved) != false
                ? async (operation, actor, limit, values, stop) =>
                {
                    using FieldProtection.Operation? fields = protection?.Begin();
                    DatabaseRead reader = new(catalog.Provider, open, expected, fields);
                    return await reader.FetchAsync(operation, actor, limit, values, stop).ConfigureAwait(false);
                } : null, verify, cancellationToken);
    }

    public static Task<ReviewedReadService?> OpenAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, ReadRecordAsync read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts,
            (catalog, _) => catalog.Provider == RowProvider.Sqlite && catalog.Operations.Values.All(static op => op.MostRows == 1)
                ? async (operation, _, _, values, stop) =>
                {
                    string? row = await read(operation.Sent, values, stop).ConfigureAwait(false);
                    stop.ThrowIfCancellationRequested();
                    if (row is null)
                    {
                        return operation.Effect.IsTotal ? null : [];
                    }

                    if (row.Length > Frame.Most)
                    {
                        return null;
                    }

                    var (clean, valid, detail) = DataCheck.CheckGiven(row, operation.Output);
                    return valid && detail.Length == 0 ? [clean] : null;
                } : null, null, cancellationToken);
    }

    private static async Task<ReviewedReadService?> CreateAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, Func<CommandCatalog, ApprovedActions, FetchAsync?> bind, VerifyGuestAsync? verify, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionFolder);
        if (site.Declarations.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var (approved, _) = await ApprovedActions.CheckAsync(site, new Settings(), permissionFolder, TextWriter.Null,
            TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        if (approved is null || !ActionReads.Supported(approved, verify is not null) || approved.Actions.Any(static a => !a.Effect.IsRead)
            || CommandCatalog.Read(approved, savedDatabase, reviewedContracts, cancellationToken) is not { } catalog)
        {
            return null;
        }

        return bind(catalog, approved) is { } fetch ? new ReviewedReadService(approved.RulesId, catalog, fetch, verify) : null;
    }

    public Task WriteReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Frame.WriteAsync(output, JsonSerializer.SerializeToUtf8Bytes(ready, ReadJson.Default.ReadNotice), cancellationToken);
    }

    public Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken) =>
        endpoint.ServeOnceAsync(input, output, cancellationToken);
}
