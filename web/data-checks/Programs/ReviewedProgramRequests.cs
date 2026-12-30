using System.Collections.Frozen;
using System.Data.Common;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class ReviewedProgramRequests
{
    private readonly string origin;
    private readonly ApprovedActions approved;
    private readonly CommandCatalog catalog;
    private readonly AddressBook routes;
    private readonly ProgramStore store;
    private readonly OpenDataConnectionAsync open;
    private readonly FrozenDictionary<string, string> policies;
    private readonly FieldProtection? protection;

    private ReviewedProgramRequests(string origin, ApprovedActions approved, CommandCatalog catalog, AddressBook routes,
        ProgramStore store, OpenDataConnectionAsync open, FrozenDictionary<string, string> policies, FieldProtection? protection)
    {
        this.origin = origin;
        this.approved = approved;
        this.catalog = catalog;
        this.routes = routes;
        this.store = store;
        this.open = open;
        this.policies = policies;
        this.protection = protection;
    }

    public static async Task<ReviewedProgramRequests?> OpenAsync(ProgramSite site, Uri origin,
        IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> policies,
        FieldProtection? protection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(policies);
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0
            || origin.PathAndQuery != "/" || origin.Fragment.Length != 0 || !origin.IsWellFormedOriginalString()
            || string.IsNullOrWhiteSpace(site.PermissionFolder) || site.Site is null)
        {
            return null;
        }

        var (approved, _) = await ApprovedActions.CheckAsync(site.Site, new Settings(), site.PermissionFolder,
            TextWriter.Null, TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        var expected = policies.ToFrozenDictionary(StringComparer.Ordinal);
        if (approved is null || CommandCatalog.Read(approved, site.SavedDatabase, site.ReviewedContracts, cancellationToken) is not { } catalog
            || !DatabaseCommands.Covers(catalog, expected) || protection?.Fits(approved) == false
            || ProgramStore.Open(catalog.Provider, reviewed, open, TimeProvider.System) is not { } store)
        {
            return null;
        }

        Site combined = site.Site with { Addresses = [.. site.Site.Addresses, .. approved.Routes.Select(static r => r.Address)] };
        var (book, problems) = AddressBook.ReadAddresses(combined, new Settings());
        return problems.Count == 0 ? new(origin.GetLeftPart(UriPartial.Authority), approved, catalog, book, store, open, expected, protection) : null;
    }

    public async Task<IReadOnlyList<string>?> ExecuteAsync(Guid program, ProgramApproval approval, ProgramMessage message,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(message);
        if (program == Guid.Empty || message.Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE")
            || message.Path is not { Length: > 0 and <= Frame.Most } || message.Path[0] != '/'
            || !SiteCheck.IsFieldName(message.Action) || ProgramSignature.Parse(message.SignatureInput) is not { } signature
            || !signature.Current(TimeProvider.System.GetUtcNow().ToUnixTimeSeconds())
            || routes.Find(message.Method, message.Path, query: false) is not { } address
            || message.Content.Length > address.MostBytes || message.Content.Length > Frame.Most
            || approved.Find(address.Name, message.Action) is not { Allow: ProgramAccess } action
            || !catalog.Operations.TryGetValue(action.Name, out var operation) || !operation.ProgramOnly)
        {
            return null;
        }

        ProgramMessage snapshot = message with { Content = message.Content.ToArray() };
        ProgramIdentity caller = new(program);
        ProgramAction requested = new(address.Name, action.Name);
        HumanReview review = new(approval.Reviewer, approval.At, approval.For);
        try
        {
            await using var registration = await store.LoadAsync(caller, signature.KeyId, review, approved, catalog,
                cancellationToken).ConfigureAwait(false);
            if (registration is null || !registration.Permissions.Covers(requested, catalog)
                || !signature.Verify(snapshot, origin, registration)
                || Bind(snapshot, address, action, operation) is not { } command
                || !await store.ClaimAsync(registration, signature, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return await store.WhileCurrentAsync(registration, caller, signature.KeyId, registration.Permissions.PublicKeyId,
                requested, catalog, stop => ExecuteCheckedAsync(registration, operation, command, stop), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is AccessEndedException or DbException or InvalidDataException or IOException or InvalidCastException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private ActionSql? Bind(ProgramMessage message, SiteAddress address, RowAction action, CheckedOperation operation)
    {
        if (operation.NeedsActor || operation.GuestKey.HasValue || message.Method == "GET" && !message.Content.IsEmpty)
        {
            return null;
        }

        DataResult checkedInput = SiteCheck.HasPathKey(address) ? DataCheck.CheckNumber(message.Path, address.Takes[0])
            : DataCheck.CheckTaken(message.Content, address.Takes);
        if (checkedInput.Refusal is not null)
        {
            return null;
        }

        JsonElement input = JsonElement.Parse(checkedInput.Clean.Length == 0 ? "{}" : checkedInput.Clean);
        var (key, writes, gives) = action.Effect.Fields();
        if (gives.Length != address.Gives.Count || !gives.All(address.Gives.Contains))
        {
            return null;
        }

        JsonElement selector = key is null ? default : input.GetProperty(key.Name);
        var values = writes.ToDictionary(static field => field.Name, field => input.GetProperty(field.Name), StringComparer.Ordinal);
        RowOperation row = new(action, null, selector, values, gives, operation.MostRows, false);
        return ActionSql.Prepare(row, catalog.Provider) is { } sql
            && LocalOperations.CommandId(catalog.Provider, sql.Name, sql.Text, sql.Changes) == operation.Id ? sql : null;
    }

    private async Task<string[]?> ExecuteCheckedAsync(ProgramRegistration registration, CheckedOperation operation,
        ActionSql command, CancellationToken cancellationToken)
    {
        using FieldProtection.Operation? fields = protection?.Begin();
        DatabaseRead reader = new(catalog.Provider, open, policies, fields);
        if (!operation.Changes)
        {
            return await reader.FetchAsync(operation, null, command.Limit, command.Values, cancellationToken).ConfigureAwait(false);
        }

        var values = fields?.Prepare(operation, command.Values) ?? command.Values;
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        return await ReviewedChangeService.ChangeAsync(db, catalog.Provider, reader, operation,
            policies.GetValueOrDefault(operation.Table), $"program-{registration.Permissions.Program.Value:N}", values,
            (transaction, stop) => store.ConfirmAsync(db, transaction, registration, stop), cancellationToken).ConfigureAwait(false);
    }
}
