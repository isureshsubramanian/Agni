using System.Text.Json;
using AgniWeb.Data.Checks;

Guid shop = new("497c9ee1-b648-46ac-9963-029dee296ddb");
ApprovalRule[] policy =
[
    new(ApplicationApprovalPolicy.ProgramKey, 2, [41, 42]),
    new(ApplicationApprovalPolicy.PublicAddresses, 2, [41, 42]),
    new(ApplicationApprovalPolicy.Actions, 1, [41, 42]),
];
string reference = ApplicationApprovalPolicy.ProposedReference(shop, policy)
    ?? throw new InvalidOperationException("The sample review policy was rejected.");
ApprovalRule changed = policy[0] with { PeopleRequired = 1 };
string? different = ApplicationApprovalPolicy.ProposedReference(shop, [changed, policy[1], policy[2]]);
ApprovalRule repeated = policy[0] with { Reviewers = [41, 41] };
if (different is null || different == reference || ApplicationApprovalPolicy.ProposedReference(shop, [repeated, policy[1], policy[2]]) is not null)
{
    throw new InvalidOperationException("The changed review policy did not give the expected result.");
}

var proposals = new SortedDictionary<string, SortedDictionary<string, string[]>>(StringComparer.Ordinal);
foreach (string engine in new[] { "Sqlite", "Postgres", "SqlServer" })
{
    Dictionary<string, string> empty = new(StringComparer.Ordinal);
    if (ReviewedAccountService.Open(engine, empty, static (_, _) =>
            throw new InvalidOperationException("This preview never connects to a database.")) is not null)
    {
        throw new InvalidOperationException("An account service opened without a reviewed command list.");
    }

    proposals[engine] = new(StringComparer.Ordinal)
    {
        ["Accounts and sessions"] = Names(ReviewedAccountService.ProposedCommands(engine)),
        ["Recovery"] = Names(ReviewedRecoveryService.ProposedCommands(engine)),
        ["Account notifications"] = Names(ReviewedNoticeService.ProposedCommands(engine)),
        ["Program access"] = Names(ReviewedProgramOperator.ProposedCommands(engine)),
        ["Program key expiry"] = Names(ReviewedProgramNotices.ProposedCommands(engine)),
        ["Files and saved requests"] = Names(ReviewedOperations.ProposedCommands(engine)),
    };
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
await using Stream output = Console.OpenStandardOutput();
await JsonSerializer.SerializeAsync(output, proposals, cancellationToken: deadline.Token).ConfigureAwait(false);

static string[] Names(IReadOnlyDictionary<string, string> commands) =>
    commands.Count > 0 ? [.. commands.Keys.Order(StringComparer.Ordinal)]
        : throw new InvalidOperationException("A command list was empty.");
