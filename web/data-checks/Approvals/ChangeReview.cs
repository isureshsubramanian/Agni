using System.Globalization;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public partial class ChangeReview : IDisposable
{
    private readonly ApplicationApprovalPolicy policy;
    private readonly ApprovalRule rule;
    private readonly string reference;
    private readonly string description;
    private readonly DateTimeOffset expires;
    private readonly ReviewedAccountService accounts;
    private readonly FileEventLog history;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly List<Voter> accepted = [];
    private readonly Passkeys passkeys;
    private readonly Questions questions = new(TimeProvider.System, 128);
    private readonly SignInBrake brake = new(TimeProvider.System, 128);
    private volatile Evidence? confirmed;
    private int closed;

    internal ChangeReview(ApplicationApprovalPolicy policy, ApprovalRule rule,
        string reference, string description, DateTimeOffset expires, ReviewedAccountService accounts, FileEventLog history, int originPort)
    {
        this.policy = policy;
        this.rule = rule;
        this.reference = reference;
        this.description = description;
        this.expires = expires;
        this.accounts = accounts;
        this.history = history;
        passkeys = new(originPort);
    }

    internal sealed record Voter(long Person, string First, string? Second)
    {
        public override string ToString() => nameof(Voter);
    }

    private bool Current => Volatile.Read(ref closed) == 0 && DateTimeOffset.UtcNow < expires && history.CanWrite
        && ReferenceEquals(rule, policy.RuleFor(policy.Application, rule.Change));

    public bool IsComplete => Current && confirmed is not null;

    internal Evidence? Decision => Current ? confirmed : null;

    public void Cancel() => Interlocked.Exchange(ref closed, 1);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cancel();
            serial.Dispose();
        }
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
                Request = reference[^32..],
                Detail = FormattableString.Invariant($"{rule.Change} policy {policy.Reference[^32..]} approval {accepted.Count + 1} of {rule.PeopleRequired}"),
            };
            if (!await history.RecordApprovalAsync(entry, cancellationToken).ConfigureAwait(false) || !Current)
            {
                return false;
            }

            accepted.Add(voter);
            if (accepted.Count == rule.PeopleRequired)
            {
                confirmed = new(new(reviewer, DateTimeOffset.UtcNow, reference), accounts, rule, [.. accepted]);
            }

            return true;
        }
        finally
        {
            serial.Release();
        }
    }

    internal async Task<bool> ConsumeAsync(CancellationToken cancellationToken)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Decision is not { } evidence || !await evidence.ActiveAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Current && Interlocked.Exchange(ref closed, 1) == 0;
        }
        finally
        {
            serial.Release();
        }
    }

    internal sealed record Evidence(HumanReview Review, ReviewedAccountService Accounts, ApprovalRule Rule, Voter[] People)
    {
        internal async Task<bool> ActiveAsync(CancellationToken cancellationToken)
        {
            foreach (Voter person in People)
            {
                if (!await StillActiveAsync(person, person.First, cancellationToken).ConfigureAwait(false)
                    || person.Second is { } other && !await StillActiveAsync(person, other, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            return true;
        }

        private async Task<bool> StillActiveAsync(Voter person, string credential, CancellationToken cancellationToken)
        {
            var lookup = await Accounts.DispatchAsync(new(AccountOperation.Credential) { Credential = credential }, cancellationToken).ConfigureAwait(false);
            return lookup.Success && lookup.Person == person.Person && lookup.NeedsTwo == (person.Second is not null)
                && lookup.Key?.Restore() is not null;
        }
    }
}
