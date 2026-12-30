using System.Text;
using System.Text.Json;

namespace AgniWeb.Front;

internal sealed class PermissionProposal
{
    private PermissionProposal(PermissionReview current, string document, (string Full, string Actions, string Public) descriptions)
    {
        RulesId = current.RulesId;
        PublicId = current.PublicId;
        Document = document;
        Description = descriptions.Full;
        ActionDescription = descriptions.Actions;
        PublicDescription = descriptions.Public;
    }

    internal string RulesId { get; }
    internal string PublicId { get; }
    internal string Document { get; }
    internal string Description { get; }
    internal string ActionDescription { get; }
    internal string PublicDescription { get; }

    internal static PermissionProposal? Prepare(PermissionRules rules, PermissionReview? previous, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PermissionReview current = PermissionReview.Proposed(rules);
        string document = JsonSerializer.Serialize(current, ReviewJson.Default.PermissionReview);
        if (Encoding.UTF8.GetByteCount(document) > Frame.Most)
        {
            return null;
        }

        PermissionRules? before = previous is not null && Complete(previous.Rules)
            && PermissionReview.Proposed(previous.Rules).Problem(previous, now) is null ? previous.Rules : null;
        var descriptions = ReviewOutput.Describe(current.Rules, before, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(current, document, descriptions);
    }

    private static bool Complete(PermissionRules rules)
    {
        HashSet<string> paths = new(StringComparer.Ordinal);
        HashSet<string> publicPaths = new(StringComparer.Ordinal);
        return rules.MostRows > 0 && rules.Operations?.Valid() != false && rules.PublicAddresses.All(address => CompleteAddress(address)
                && address.Access == SiteAddress.Everybody && publicPaths.Add(address.Name))
            && rules.Routes.All(route => route is not null && CompleteAddress(route.Address) && paths.Add(route.Address.Name)
                && route.Actions.Length != 0 && route.Actions.All(CompleteAction));
    }

    private static bool CompleteAction(RowAction action)
    {
        if (action is null || action.RequireAll.Any(static condition => condition is null)
            || action.Allow is Identified people && people.AnyOf.Any(static reason => reason is null))
        {
            return false;
        }

        var fields = action.Effect.Fields();
        return fields.Writes.All(static f => f is not null) && fields.Gives.All(static f => f is not null);
    }

    private static bool CompleteAddress(SiteAddress address) =>
        address is not null && address.Takes.All(static f => f is not null) && address.Gives.All(static f => f is not null);
}
