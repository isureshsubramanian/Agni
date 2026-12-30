using AgniWatch;

namespace AgniWeb.Data.Checks;

public sealed class ProgramKeyReview : ChangeReview
{
    private readonly ReviewedProgramOperator owner;
    private readonly Guid application;
    private ProgramApproval? result;

    internal ProgramKeyReview(ReviewedProgramOperator owner, ApplicationApprovalPolicy policy, ApprovalRule rule,
        ProgramKeyProposal proposal, DateTimeOffset expires, ReviewedAccountService accounts, FileEventLog history, int originPort)
        : base(policy, rule, proposal.Reference, proposal.Description, expires, accounts, history, originPort)
    {
        this.owner = owner;
        application = policy.Application;
    }

    public ProgramApproval? Result
    {
        get
        {
            if (Decision?.Review is not { } approved)
            {
                return null;
            }

            return LazyInitializer.EnsureInitialized(ref result, () =>
                new ProgramApproval(approved.Reviewer, approved.At, approved.For) { Evidence = this });
        }
    }

    internal Task<bool> ConsumeAsync(ReviewedProgramOperator sender, Guid application, ProgramApproval approval,
        CancellationToken cancellationToken) =>
        ReferenceEquals(owner, sender) && this.application == application && ReferenceEquals(Result, approval)
            ? base.ConsumeAsync(cancellationToken) : Task.FromResult(false);
}
