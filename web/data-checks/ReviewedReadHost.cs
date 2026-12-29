using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class ReviewedReadHost(string savedDatabase, IReadOnlyList<string> reviewedContracts,
    Stream readiness, Func<CancellationToken, Task<Stream>> connectAsync)
{
    public Task<int> RunAsync(Stream starter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(starter);
        return Front.Program.StartAsync(starter, OpenAsync, cancellationToken);
    }

    internal async Task<LocalOperations?> OpenAsync(ApprovedActions approved, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (readiness is null || connectAsync is null
            || CommandCatalog.Read(approved, savedDatabase, reviewedContracts, cancellationToken) is not { } catalog)
        {
            return null;
        }

        ReadNotice? ready = await ReadNotice.ReadAsync(readiness, approved, cancellationToken).ConfigureAwait(false);
        if (ready is null || ready.Commands.Count != catalog.Ids.Count
            || ready.Commands.Any(pair => !catalog.Ids.TryGetValue(pair.Key, out string? id) || id != pair.Value))
        {
            return null;
        }

        return new LocalOperations(catalog.Provider, catalog.Ids, connectAsync);
    }
}
