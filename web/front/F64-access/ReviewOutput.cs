using System.Text;
using System.Text.Json;

namespace AgniWeb.Front;

internal static class ReviewOutput
{
    internal static async Task ShowAsync(PermissionReview current, PermissionReview? previous,
        TextWriter explanation, TextWriter proposal, CancellationToken cancellationToken)
    {
        string draft = JsonSerializer.Serialize(current, ReviewJson.Default.PermissionReview);
        if (Encoding.UTF8.GetByteCount(draft) > Frame.Most)
        {
            await explanation.WriteLineAsync("The permission review exceeds the file size limit.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        StringBuilder lines = new();
        lines.AppendLine("Proposed permissions only. No decision has been recorded.");
        lines.AppendLine(Culture($"Shared request limit: {current.Rules.MostRows} rows."));
        Dictionary<string, ActionRoute> before = new(StringComparer.Ordinal);
        if (previous?.Rules is { } old)
        {
            if (old.MostRows != current.Rules.MostRows)
            {
                lines.AppendLine(Culture($"Previous request limit: {old.MostRows} rows."));
            }

            foreach (ActionRoute route in old.Routes)
            {
                if (route is not null)
                {
                    before.TryAdd(route.Address.Name, route);
                }
            }
        }

        foreach (ActionRoute route in current.Rules.Routes)
        {
            string name = route.Address.Name;
            string status = !before.Remove(name, out ActionRoute? prior) ? "New" :
                JsonElement.DeepEquals(JsonSerializer.SerializeToElement(prior, DeclarationJson.Default.ActionRoute),
                    JsonSerializer.SerializeToElement(route, DeclarationJson.Default.ActionRoute)) ? "Unchanged" : "Changed";
            lines.AppendLine($"{status}  {name}  Admission: {JsonSerializer.Serialize(route.Address.Access, DeclarationJson.Default.String)}");
            foreach (RowAction action in route.Actions)
            {
                string who = action.Allow switch
                {
                    PublicAccess => "public",
                    ProgramAccess => "a verified program with a separate operator grant for this action",
                    ProofForOne => "current proof for this action and record",
                    Identified identified => "verified person with any of " + string.Join(" OR ", identified.AnyOf.Select(ReasonText)),
                    _ => throw new InvalidOperationException(),
                };
                lines.AppendLine($"  {action.Name} on {action.Resource.Table} for {who}");
                foreach (Condition condition in action.RequireAll)
                {
                    lines.AppendLine(condition is MemberOf member
                        ? $"    Also require membership for {member.Field} via {Link(member.Via)}."
                        : $"    Also require {condition.Field} to be true.");
                }

                lines.AppendLine("    " + EffectText(action.Effect));
            }
        }

        foreach (string removed in before.Keys)
        {
            lines.AppendLine("Removed  " + JsonSerializer.Serialize(removed, DeclarationJson.Default.String));
        }

        lines.AppendLine("Review the full JSON against the last reviewed copy. Only a person may enter each decision.");
        lines.AppendLine("Use reviewer, at (UTC time) and for (the matching rulesId or publicId) in each applicable review.");
        lines.AppendLine("The operator installs the reviewed file as " + PermissionReview.FileName + ".");
        await explanation.WriteAsync(lines.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        await proposal.WriteLineAsync(draft.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static string Link(Relation link) => $"{link.Table} ({link.Person}, {link.Target})";

    private static string ReasonText(Reason reason) => reason switch
    {
        Role role => "role " + JsonSerializer.Serialize(role.Name, DeclarationJson.Default.String),
        Related related => "link via " + Link(related.Via),
        Owner => "ownership",
        _ => throw new InvalidOperationException(),
    };

    private static string EffectText(Effect effect) => effect switch
    {
        ReadOne one => $"Read by {one.KeyFrom.Name}. Return {Names(one.Gives)}.",
        ReadMany list => Culture($"Read up to {list.Most}. Return {Names(list.Gives)}."),
        CountRows count => $"Count all matching records. Return {Names([count.Gives])} as one row.",
        Sum sum => $"Sum {Names([sum.Source])} over all matching records. Return {Names([sum.Gives])} as one row.",
        ChangeOne change => $"Change by {change.KeyFrom.Name}. Write {Names(change.Writes)}. Return {Names(change.Gives)}.",
        Create add => $"Create. Write {Names(add.Writes)}. Return {Names(add.Gives)}.",
        RemoveOne remove => $"Remove by {remove.KeyFrom.Name}.",
        _ => throw new InvalidOperationException(),
    };

    private static string Names(Field[] fields) => fields.Length == 0 ? "no fields" :
        string.Join(", ", fields.Select(static f => f.Personal ? f.Name + " (personal)" : f.Name));

    private static string Culture(FormattableString text) => FormattableString.Invariant(text);
}
