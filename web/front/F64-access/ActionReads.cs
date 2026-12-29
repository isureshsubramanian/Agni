using AgniWatch;

namespace AgniWeb.Front;

internal delegate Task<LocalOperations?> OpenReads(ApprovedActions approved, CancellationToken cancellationToken);

internal sealed class ActionReads(ApprovedActions approved, IApprovedOperations operations)
{
    internal static bool Supported(ApprovedActions actions) => actions.Routes.All(static route =>
        route.Address.Method == "GET" && SiteCheck.HasPathKey(route.Address)
        && route.Actions.All(action => action.Allow is PublicAccess or Identified
            && action.Effect is ReadOne read && read.Gives.Length > 0 && read.Gives.Length == route.Address.Gives.Count
            && read.Gives.All(route.Address.Gives.Contains)));

    internal bool Handles(SiteAddress address) => approved.HasRoute(address.Name);

    internal async Task<(Refusal? Refusal, Reply? Reply)> AnswerAsync(
        SiteAddress address, TestPerson? person, string input, Reply reply, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (reply is not { Status: 200, Body.Length: 0, Action: { Length: > 0 } name }
            || !SiteCheck.IsFieldName(name))
        {
            return (InvalidAnswer, null);
        }

        using ActionVisit? visit = approved.Begin(address.Name, person, input);
        if (visit is null)
        {
            return (Missing, null);
        }

        IReadOnlyList<string>? rows;
        try
        {
            rows = await visit.RunAsync(name, operations, null, cancellationToken).ConfigureAwait(false);
        }
        catch (PolicyStoppedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (new Refusal(Missing.Status, Missing.Sentence, Events.ProgramFailed, "independent database policy refused the action"), null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return rows switch
        {
            { Count: 1 } => (null, new Reply(200, rows[0])),
            { Count: 0 } => (Missing, null),
            _ => (InvalidAnswer, null),
        };
    }

    internal static Refusal InvalidAnswer { get; } =
        new(500, "The request could not be completed.", Events.ProgramFailed, "invalid action response");

    private static Refusal Missing { get; } =
        new(404, "The requested record is unavailable.", Events.NoSuchAddress, "no visible record");
}
