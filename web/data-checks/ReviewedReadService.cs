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

    private delegate Task<string?> FetchAsync(CheckedOperation operation, long? actor, IReadOnlyList<object> values, CancellationToken cancellationToken);

    private ReviewedReadService(string rulesId, CommandCatalog catalog, FetchAsync read)
    {
        ready = new(rulesId, catalog.Ids);
        endpoint = new(catalog.Operations.Values.Select(operation => operation.Bind(async (actor, _, values, stop) =>
        {
            string? row;
            try
            {
                row = await read(operation, actor, values, stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is DbException or InvalidDataException or IOException or InvalidCastException)
            {
                stop.ThrowIfCancellationRequested();
                return null;
            }

            stop.ThrowIfCancellationRequested();
            if (row is null)
            {
                return [];
            }

            if (row.Length > Frame.Most)
            {
                return null;
            }

            var (clean, valid, detail) = DataCheck.CheckGiven(row, operation.Output);
            return valid && detail.Length == 0 ? [clean] : null;
        })));
    }

    public static Task<ReviewedReadService?> OpenDatabaseAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(policies);
        var expected = policies.ToFrozenDictionary(StringComparer.Ordinal);
        return CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, catalog =>
            DatabaseCommands.Covers(catalog, expected)
                ? new DatabaseRead(catalog.Provider, open, expected).FetchAsync : null, cancellationToken);
    }

    public static Task<ReviewedReadService?> OpenAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, ReadRecordAsync read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts,
            catalog => catalog.Provider == RowProvider.Sqlite
                ? (operation, _, values, stop) => read(operation.Sent, values, stop) : null, cancellationToken);
    }

    private static async Task<ReviewedReadService?> CreateAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, Func<CommandCatalog, FetchAsync?> bind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionFolder);
        if (site.Declarations.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var (approved, _) = await ApprovedActions.CheckAsync(site, new Settings(), permissionFolder, TextWriter.Null,
            TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        if (approved is null || !ActionReads.Supported(approved)
            || CommandCatalog.Read(approved, savedDatabase, reviewedContracts, cancellationToken) is not { } catalog)
        {
            return null;
        }

        return bind(catalog) is { } fetch ? new ReviewedReadService(approved.RulesId, catalog, fetch) : null;
    }

    public Task WriteReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Frame.WriteAsync(output, JsonSerializer.SerializeToUtf8Bytes(ready, ReadJson.Default.ReadNotice), cancellationToken);
    }

    public Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken) =>
        endpoint.ServeOnceAsync(input, output, cancellationToken);
}
