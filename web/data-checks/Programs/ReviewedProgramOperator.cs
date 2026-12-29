using System.Security.Cryptography.X509Certificates;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public readonly record struct ProgramAction(string Address, string Name);

public sealed record ProgramKeyRequest(Guid Program, PublicKey PublicKey, DateTimeOffset Expires, ProgramAction[] Actions);

public sealed record ProgramSite(Site Site, string PermissionFolder, string SavedDatabase, IReadOnlyList<string> ReviewedContracts);

public sealed record ProgramApproval(string Reviewer, DateTimeOffset At, string For);

public sealed class ReviewedProgramOperator
{
    private readonly RowProvider provider;
    private readonly ProgramStore store;

    private ReviewedProgramOperator(RowProvider provider, ProgramStore store)
    {
        this.provider = provider;
        this.store = store;
    }

    private static RowProvider Engine(string name) =>
        Enum.TryParse(name, out RowProvider provider) && Enum.IsDefined(provider) && provider.ToString() == name
            ? provider : throw new ArgumentException("Unsupported program database.", nameof(name));

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => ProgramStore.ProposedCommands(Engine(engine));

    public static ReviewedProgramOperator? Open(string engine, IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open)
    {
        RowProvider provider = Engine(engine);
        return ProgramStore.Open(provider, reviewed, open, TimeProvider.System) is { } store ? new(provider, store) : null;
    }

    public async Task<string?> ProposeAsync(ProgramSite site, ProgramKeyRequest request, CancellationToken cancellationToken) =>
        (await PrepareAsync(site, request, cancellationToken).ConfigureAwait(false))?.Reference;

    public async Task<ProgramKeyProposal?> PrepareAsync(ProgramSite site, ProgramKeyRequest request, CancellationToken cancellationToken)
    {
        var (permissions, current, approved) = await CheckAsync(site, request, cancellationToken).ConfigureAwait(false);
        if (permissions is null || current is null || approved is null)
        {
            return null;
        }

        await using ProgramRegistration proposal = new(permissions);
        return ProgramKeyProposal.Prepare(proposal, approved, current, cancellationToken);
    }

    public async Task<string?> IssueAsync(ProgramSite site, ProgramKeyRequest request, ProgramApproval approval,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(approval);
        var (permissions, current, _) = await CheckAsync(site, request, cancellationToken).ConfigureAwait(false);
        if (permissions is null || current is null)
        {
            return null;
        }

        HumanReview review = new(approval.Reviewer, approval.At, approval.For);
        await using var proposal = ProgramRegistration.FromReview(permissions, review);
        return proposal is null ? null : await store.IssueAsync(proposal, review, current, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> CancelAsync(Guid program, string keyId, CancellationToken cancellationToken) =>
        store.CancelAsync(new(program), keyId, cancellationToken);

    public Task<int> PruneRequestsAsync(CancellationToken cancellationToken) =>
        store.PruneRequestsAsync(cancellationToken);

    public Task<int> PruneCancelledAsync(CancellationToken cancellationToken) =>
        store.PruneCancelledAsync(cancellationToken);

    private async Task<(ProgramPermissions? Permissions, CommandCatalog? Catalog, ApprovedActions? Approved)> CheckAsync(ProgramSite site,
        ProgramKeyRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(request);
        if (site.Site is null || string.IsNullOrWhiteSpace(site.PermissionFolder) || request.Actions is null
            || request.Expires <= TimeProvider.System.GetUtcNow())
        {
            return default;
        }

        var (approved, _) = await ApprovedActions.CheckAsync(site.Site, new Settings(), site.PermissionFolder,
            TextWriter.Null, TextWriter.Null, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        if (approved is null || CommandCatalog.Read(approved, site.SavedDatabase, site.ReviewedContracts, cancellationToken)
            is not { } current || current.Provider != provider)
        {
            return default;
        }

        return (ProgramPermissions.Propose(approved, current, new(request.Program), request.PublicKey, request.Expires, request.Actions), current, approved);
    }
}
