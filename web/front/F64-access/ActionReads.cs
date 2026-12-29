using AgniWatch;

namespace AgniWeb.Front;

internal delegate Task<LocalOperations?> OpenReads(ApprovedActions approved, CancellationToken cancellationToken);

internal sealed class ActionReads(ApprovedActions approved, IApprovedOperations operations)
{
    internal static bool Supported(ApprovedActions actions) => actions.Routes.All(static route =>
        route.Actions.All(action => Supports(route.Address, action)));

    private static bool Supports(SiteAddress address, RowAction action)
    {
        Field[] fields = action.Effect.Fields().Gives;
        if (fields.Length != address.Gives.Count || !fields.All(address.Gives.Contains))
        {
            return false;
        }

        return action.Effect switch
        {
            ReadOne => action.Allow is PublicAccess or Identified && fields.Length > 0 && SiteCheck.HasPathKey(address),
            ReadMany => action.Allow is PublicAccess or Identified && fields.Length > 0 && address.Method == "GET" && address.Takes.Count == 0,
            Create when action.RequireAll.Length != 0 => false,
            Create or ChangeOne or RemoveOne => action.Allow is Identified && address.Access != SiteAddress.Everybody && address.Method != "GET",
            _ => false,
        };
    }

    internal bool IsList(SiteAddress address, string name) =>
        approved.Find(address.Name, name)?.Effect is ReadMany;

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
        if (rows is not null && approved.Find(address.Name, name) is { } action)
        {
            if (action.Effect is ReadMany)
            {
                return (null, new Reply(200, "[" + string.Join(',', rows) + "]") { Action = name });
            }

            if (action.Effect is ChangeOne { Gives.Length: 0 } or Create { Gives.Length: 0 } or RemoveOne && rows.Count == 0)
            {
                return (null, new Reply(204, ""));
            }
        }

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
