using System.Globalization;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ProgramKeyReview : IDisposable
{
    private readonly ReviewedProgramOperator owner;
    private readonly ApplicationApprovalPolicy policy;
    private readonly ApprovalRule rule;
    private readonly ProgramKeyProposal proposal;
    private readonly DateTimeOffset expires;
    private readonly ReviewedAccountService accounts;
    private readonly FileEventLog history;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly List<Voter> accepted = [];
    private readonly Passkeys passkeys;
    private readonly Questions questions = new(TimeProvider.System, 128);
    private readonly SignInBrake brake = new(TimeProvider.System, 128);
    private volatile ProgramApproval? confirmed;
    private int closed;

    internal ProgramKeyReview(ReviewedProgramOperator owner, ApplicationApprovalPolicy policy, ApprovalRule rule,
        ProgramKeyProposal proposal, DateTimeOffset expires, ReviewedAccountService accounts, FileEventLog history, int originPort)
    {
        this.owner = owner;
        this.policy = policy;
        this.rule = rule;
        this.proposal = proposal;
        this.expires = expires;
        this.accounts = accounts;
        this.history = history;
        passkeys = new(originPort);
    }

    private sealed record Voter(long Person, string First, string? Second)
    {
        public override string ToString() => nameof(Voter);
    }

    private bool Current => Volatile.Read(ref closed) == 0 && DateTimeOffset.UtcNow < expires && history.CanWrite
        && ReferenceEquals(rule, policy.RuleFor(policy.Application, ApplicationApprovalPolicy.ProgramKey));

    public ProgramApproval? Result => Current ? confirmed : null;

    public void Cancel() => Interlocked.Exchange(ref closed, 1);

    public void Dispose()
    {
        Cancel();
        serial.Dispose();
    }

    private async Task<bool> AcceptAsync(Voter voter, CancellationToken cancellationToken)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Current || confirmed is not null || !rule.Reviewers.Contains(voter.Person)
                || accepted.Any(previous => previous.Person == voter.Person))
            {
                return false;
            }

            string reviewer = "person-" + voter.Person.ToString(CultureInfo.InvariantCulture);
            Happening entry = new(Events.ChangeApproved)
            {
                Who = reviewer,
                Address = policy.Application.ToString("N"),
                Request = proposal.Reference[^32..],
                Detail = FormattableString.Invariant($"program-key policy {policy.Reference[^32..]} approval {accepted.Count + 1} of {rule.PeopleRequired}"),
            };
            if (!await history.RecordApprovalAsync(entry, cancellationToken).ConfigureAwait(false) || !Current)
            {
                return false;
            }

            accepted.Add(voter);
            if (accepted.Count == rule.PeopleRequired)
            {
                confirmed = new(reviewer, DateTimeOffset.UtcNow, proposal.Reference) { Evidence = this };
            }

            return true;
        }
        finally
        {
            serial.Release();
        }
    }

    internal async Task<bool> ConsumeAsync(ReviewedProgramOperator sender, Guid application, ProgramApproval approval,
        CancellationToken cancellationToken)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(owner, sender) || policy.Application != application || !ReferenceEquals(confirmed, approval)
                || !Current || accepted.Count != rule.PeopleRequired)
            {
                return false;
            }

            foreach (Voter person in accepted)
            {
                if (!await StillActiveAsync(person, person.First, cancellationToken).ConfigureAwait(false)
                    || person.Second is { } other && !await StillActiveAsync(person, other, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!Current)
            {
                return false;
            }

            return Interlocked.Exchange(ref closed, 1) == 0;
        }
        finally
        {
            serial.Release();
        }
    }

    private async Task<bool> StillActiveAsync(Voter person, string credential, CancellationToken cancellationToken)
    {
        var lookup = await accounts.DispatchAsync(new(AccountOperation.Credential) { Credential = credential }, cancellationToken).ConfigureAwait(false);
        return lookup.Success && lookup.Person == person.Person && lookup.NeedsTwo == (person.Second is not null)
            && lookup.Key?.Restore() is not null;
    }
}
