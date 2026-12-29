using System.Collections.Frozen;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed record GuestGrant(string Action, string Table, object Record, Guid? HistoryReference = null);

public delegate Task<GuestGrant?> VerifyGuestAsync(string proof, CancellationToken cancellationToken);

public sealed class ReviewedChangeService
{
    private readonly ReadNotice ready;
    private readonly DataEndpoint endpoint;

    private ReviewedChangeService(string rulesId, CommandCatalog catalog, OpenDataConnectionAsync open,
        IReadOnlyDictionary<string, string> policies, VerifyGuestAsync? verify, FieldProtection? protection)
    {
        ready = new(rulesId, catalog.Ids) { CanStop = true };
        endpoint = new(catalog.Operations.Values.Select(operation => operation.Bind(verify, async (actor, limit, values, reference, stop) =>
        {
            try
            {
                using FieldProtection.Operation? fields = protection?.Begin();
                DatabaseRead reader = new(catalog.Provider, open, policies, fields);
                if (!operation.Changes)
                {
                    return await reader.FetchAsync(operation, actor, limit, values, stop).ConfigureAwait(false);
                }

                if (actor is not > 0 && reference is null)
                {
                    return null;
                }

                values = fields?.Prepare(operation, values) ?? values;
                await using DbConnection connection = await open(actor, stop).ConfigureAwait(false);
                return await ChangeAsync(connection, catalog.Provider, reader, operation, policies.GetValueOrDefault(operation.Table),
                    reference ?? actor!.Value.ToString(CultureInfo.InvariantCulture), values, null, stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is DbException or InvalidDataException or IOException or InvalidCastException)
            {
                stop.ThrowIfCancellationRequested();
                return null;
            }
        })));
    }

    public static Task<ReviewedChangeService?> OpenAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        CancellationToken cancellationToken) =>
        CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, false, null, null, cancellationToken);

    public static Task<ReviewedChangeService?> OpenActionsAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        CancellationToken cancellationToken) =>
        CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, true, null, null, cancellationToken);

    public static Task<ReviewedChangeService?> OpenActionsAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        VerifyGuestAsync verify, CancellationToken cancellationToken) =>
        CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, true, verify, null, cancellationToken);

    public static Task<ReviewedChangeService?> OpenProtectedActionsAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        FieldProtection protection, VerifyGuestAsync? verify, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protection);
        return CreateAsync(site, permissionFolder, savedDatabase, reviewedContracts, open, policies, true, verify, protection, cancellationToken);
    }

    private static async Task<ReviewedChangeService?> CreateAsync(Site site, string permissionFolder, string savedDatabase,
        IReadOnlyList<string> reviewedContracts, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        bool mixed, VerifyGuestAsync? verify, FieldProtection? protection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionFolder);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(policies);
        cancellationToken.ThrowIfCancellationRequested();
        if (site.Declarations.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var expected = policies.ToFrozenDictionary(StringComparer.Ordinal);
        var (approved, _) = await ApprovedActions.CheckAsync(site, new Settings(), permissionFolder, TextWriter.Null,
            TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        if (approved is null || (mixed ? !ActionReads.Supported(approved, verify is not null)
            : approved.Actions.Any(static action => action is not { Effect: ChangeOne, Allow: Identified }))
            || CommandCatalog.Read(approved, savedDatabase, reviewedContracts, cancellationToken) is not { } catalog
            || !DatabaseCommands.Covers(catalog, expected) || protection?.Fits(approved) == false)
        {
            return null;
        }

        return new ReviewedChangeService(approved.RulesId, catalog, open, expected, verify, protection);
    }

    public Task WriteReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Frame.WriteAsync(output, JsonSerializer.SerializeToUtf8Bytes(ready, ReadJson.Default.ReadNotice), cancellationToken);
    }

    public Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken) =>
        endpoint.ServeOnceAsync(input, output, cancellationToken);

    internal static async Task<string[]?> ChangeAsync(DbConnection connection, RowProvider provider, DatabaseRead reader,
        CheckedOperation operation, string? policy, string changedBy, IReadOnlyList<object> values,
        Func<DbTransaction, CancellationToken, Task<bool>>? confirm, CancellationToken cancellationToken)
    {
        await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await DatabaseCommands.HasRuleAsync(connection, transaction, provider, operation.Table, policy, operation.Effect, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        string[]? result;
        await using (DbCommand change = DatabaseCommands.Prepare(connection, transaction, provider, operation.Sent, values))
        {
            result = await ApplyAsync(change, reader, operation, cancellationToken).ConfigureAwait(false);
        }

        if (result is null || result.Length != operation.MostRows)
        {
            return operation.ConditionalCreate ? null : result;
        }

        const string named = "insert into agni_changes (at_ms, command, rows_changed, changed_by) values (@p1, @p2, @p3, @p4)";
        const string positional = "insert into agni_changes (at_ms, command, rows_changed, changed_by) values ($1, $2, $3, $4)";
        object[] facts = [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), operation.Action, 1L, changedBy];
        await using (DbCommand history = DatabaseCommands.Prepare(connection, transaction, provider,
            provider == RowProvider.Postgres ? positional : named, facts))
        {
            if (await history.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                return null;
            }
        }

        if (confirm is not null && !await confirm(transaction, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    private static async Task<string[]?> ApplyAsync(DbCommand change, DatabaseRead reader, CheckedOperation operation,
        CancellationToken cancellationToken)
    {
        if (operation.Output.Length == 0)
        {
            return await change.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1 ? [] : null;
        }

        return await reader.ReadAsync(change, operation, 1, cancellationToken).ConfigureAwait(false);
    }
}
