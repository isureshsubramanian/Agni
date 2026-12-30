using System.Text;
using System.Text.Json;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class PermissionReceipt
{
    internal PermissionReceipt(Guid application, string document, ChangeReview.Evidence? publicReview)
    {
        Application = application;
        Document = document;
        PublicReview = publicReview;
    }

    public Guid Application { get; }
    public string Document { get; }
    internal ChangeReview.Evidence? PublicReview { get; }
}

public sealed class PermissionChange : IDisposable
{
    private readonly ApplicationApprovalPolicy policy;
    private readonly string folder;
    private readonly string? baseline;
    private readonly DateTimeOffset expires;
    private readonly FileEventLog history;
    private readonly ChangeReview.Evidence? reused;
    private int closed;

    private PermissionChange(ApplicationApprovalPolicy policy, string folder, string? baseline, DateTimeOffset expires,
        FileEventLog history, ChangeReview actions, ChangeReview? addresses, ChangeReview.Evidence? reused)
    {
        this.policy = policy;
        this.folder = folder;
        this.baseline = baseline;
        this.expires = expires;
        this.history = history;
        Actions = actions;
        PublicAddresses = addresses;
        this.reused = reused;
    }

    public ChangeReview Actions { get; }
    public ChangeReview? PublicAddresses { get; }
    public bool ReusesPublicApproval => reused is not null;

    public static async Task<PermissionChange?> StartAsync(Guid application, Site site, string folder,
        ApplicationApprovalPolicy policy, ReviewedAccountService accounts, FileEventLog history, int originPort,
        DateTimeOffset expires, PermissionReceipt? previous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!history.CanWrite || expires <= DateTimeOffset.UtcNow
            || policy.RuleFor(application, ApplicationApprovalPolicy.Actions) is not { } actions
            || Rules(site) is not { } rules)
        {
            return null;
        }

        var (saved, error) = await PermissionReview.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        if (error is not null || PermissionProposal.Prepare(rules, saved, DateTimeOffset.UtcNow, cancellationToken) is not { } proposal
            || Encoding.UTF8.GetByteCount(proposal.ActionDescription) > Frame.Most
            || Encoding.UTF8.GetByteCount(proposal.PublicDescription) > Frame.Most)
        {
            return null;
        }

        string? baseline = Record(saved);
        ChangeReview.Evidence? reused = null;
        ChangeReview? addresses = null;
        if (rules.PublicAddresses.Length != 0)
        {
            if (policy.RuleFor(application, ApplicationApprovalPolicy.PublicAddresses) is not { } rule)
            {
                return null;
            }

            if (previous?.PublicReview is { } prior && previous.Application == application && previous.Document == baseline
                && prior.Review.Matches(proposal.PublicId, DateTimeOffset.UtcNow) && saved?.PublicReview == prior.Review
                && ReferenceEquals(prior.Rule, rule) && ReferenceEquals(prior.Accounts, accounts)
                && await prior.ActiveAsync(cancellationToken).ConfigureAwait(false))
            {
                reused = prior;
            }
            else
            {
                addresses = Step(rule, proposal.PublicId, proposal.PublicDescription);
            }
        }

        return new(policy, folder, baseline, expires, history, Step(actions, proposal.RulesId, proposal.ActionDescription), addresses, reused);

        ChangeReview Step(ApprovalRule rule, string id, string description) =>
            new(policy, rule, id, description, expires, accounts, history, originPort);
    }

    public async Task<PermissionReceipt?> CompleteAsync(Guid application, Site current, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref closed) != 0 || application != policy.Application || Actions.Decision is not { } actions
            || Rules(current) is not { } rules)
        {
            return null;
        }

        var prior = reused ?? PublicAddresses?.Decision;
        PermissionReview check = PermissionReview.Proposed(rules);
        PermissionReview reviewed = check with { ActionReview = actions.Review, PublicReview = prior?.Review };
        if (check.Problem(reviewed, DateTimeOffset.UtcNow) is not null)
        {
            return null;
        }

        var (saved, error) = await PermissionReview.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        if (error is not null || baseline != Record(saved) || Interlocked.CompareExchange(ref closed, 1, 0) != 0)
        {
            return null;
        }

        if (!await Actions.ConsumeAsync(cancellationToken).ConfigureAwait(false)
            || PublicAddresses is not null && !await PublicAddresses.ConsumeAsync(cancellationToken).ConfigureAwait(false)
            || reused is not null && !await reused.ActiveAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        string document = JsonSerializer.Serialize(reviewed, DeclarationJson.Default.PermissionReview);
        cancellationToken.ThrowIfCancellationRequested();
        return history.CanWrite && expires > DateTimeOffset.UtcNow && Encoding.UTF8.GetByteCount(document) <= Frame.Most
            && ReferenceEquals(policy.RuleFor(application, ApplicationApprovalPolicy.Actions), actions.Rule)
            && (prior is null || ReferenceEquals(policy.RuleFor(application, ApplicationApprovalPolicy.PublicAddresses), prior.Rule))
            ? new(application, document, prior) : null;
    }

    private static string? Record(PermissionReview? saved) => saved is null ? null
        : JsonSerializer.Serialize(saved, DeclarationJson.Default.PermissionReview);

    private static PermissionRules? Rules(Site site)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (site.Declarations.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        _ = DeclarationCheck.Validate(site, new Settings(), out Declarations? valid);
        return valid is null ? null : PermissionRules.From(site, valid);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref closed, 1);
        Actions.Dispose();
        PublicAddresses?.Dispose();
    }
}
