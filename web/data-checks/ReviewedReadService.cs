using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public delegate Task<string?> ReadRecordAsync(string command, IReadOnlyList<object> values, CancellationToken cancellationToken);

public sealed class ReviewedReadService
{
    private readonly ReadNotice ready;
    private readonly DataEndpoint endpoint;

    private ReviewedReadService(string rulesId, CommandCatalog catalog, ReadRecordAsync read)
    {
        ready = new(rulesId, catalog.Ids);
        endpoint = new(catalog.Operations.Values.Select(operation => operation.Bind(async (_, _, values, stop) =>
        {
            string? row = await read(operation.Sent, values, stop).ConfigureAwait(false);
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

    public static async Task<ReviewedReadService?> OpenAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, ReadRecordAsync read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionFolder);
        ArgumentNullException.ThrowIfNull(read);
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

        return new ReviewedReadService(approved.RulesId, catalog, read);
    }

    public Task WriteReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Frame.WriteAsync(output, JsonSerializer.SerializeToUtf8Bytes(ready, ReadJson.Default.ReadNotice), cancellationToken);
    }

    public Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken) =>
        endpoint.ServeOnceAsync(input, output, cancellationToken);
}
