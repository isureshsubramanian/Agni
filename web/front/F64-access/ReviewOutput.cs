using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace AgniWeb.Front;

internal static class ReviewOutput
{
    internal static async Task ShowAsync(PermissionRules rules, PermissionReview? previous, DateTimeOffset now,
        TextWriter explanation, TextWriter proposal, CancellationToken cancellationToken)
    {
        if (PermissionProposal.Prepare(rules, previous, now, cancellationToken) is not { } prepared)
        {
            await explanation.WriteLineAsync("The permission review exceeds the file size limit.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        await explanation.WriteAsync(prepared.Description.AsMemory(), cancellationToken).ConfigureAwait(false);
        await proposal.WriteLineAsync(prepared.Document.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    internal static (string Full, string Actions, string Public) Describe(PermissionRules current, PermissionRules? previous,
        CancellationToken cancellationToken)
    {
        string comparison = previous is null ? "No matching reviewed copy is available for comparison." + Environment.NewLine : "";
        StringBuilder lines = new(comparison);
        if (previous is not null && previous.MostRows != current.MostRows)
        {
            lines.AppendLine(Culture($"The row limit per request changes from {previous.MostRows} to {current.MostRows}."));
        }
        else
        {
            lines.AppendLine(Culture($"The row limit per request is {current.MostRows}."));
        }

        lines.AppendLine("Action permissions");
        Compare(lines, current.Routes, previous?.Routes, static route => route.Address.Name, DeclarationJson.Default.ActionRoute,
            DescribeRoute, cancellationToken);
        if (current.Operations is not null || previous?.Operations is not null)
        {
            lines.AppendLine("Named application operations");
            Compare(lines, current.Operations?.Files ?? [], previous?.Operations?.Files, static f => f.Name,
                DeclarationJson.Default.FileOperations, DescribeFiles, cancellationToken);
            Compare(lines, current.Operations?.Changes ?? [], previous?.Operations?.Changes, static c => c.Name,
                DeclarationJson.Default.SavedChange, DescribeChange, cancellationToken);
            Compare(lines, current.Operations?.Calls ?? [], previous?.Operations?.Calls, static c => c.Name,
                DeclarationJson.Default.CallPolicy, DescribeCall, cancellationToken);
            Compare(lines, current.Operations?.CallRoutes ?? [], previous?.Operations?.CallRoutes, static r => r.Address.Name,
                DeclarationJson.Default.CallRoute, DescribeCallRoute, cancellationToken);
        }

        StringBuilder addresses = new();
        if (current.PublicAddresses.Length != 0 || previous?.PublicAddresses.Length > 0)
        {
            addresses.AppendLine("Public addresses need separate review. Reaching an address alone grants no access to records.");
            Compare(addresses, current.PublicAddresses, previous?.PublicAddresses, static address => address.Name,
                DeclarationJson.Default.SiteAddress, DescribeAddress, cancellationToken);
        }

        string actions = lines.Append(addresses).ToString();
        lines.Clear();
        lines.AppendLine("Proposed permissions only. No decision has been recorded.");
        lines.Append(actions);
        lines.AppendLine("Review the full JSON against the last reviewed copy. Only a person may enter each decision.");
        lines.AppendLine("Use reviewer, at (UTC time) and for (the matching rulesId or publicId) in each applicable review.");
        lines.AppendLine("The operator installs the reviewed file as " + PermissionReview.FileName + ".");
        if (current.PublicAddresses.Length == 0)
        {
            addresses.AppendLine("No public addresses are proposed.");
        }

        return (lines.ToString(), actions, addresses.Insert(0, comparison).ToString());
    }

    private static void Compare<T>(StringBuilder lines, T[] current, T[]? previous, Func<T, string> name,
        JsonTypeInfo<T> type, Action<StringBuilder, T> describe, CancellationToken cancellationToken) where T : class
    {
        var before = (previous ?? []).ToDictionary(name, StringComparer.Ordinal);
        foreach (T item in current)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = name(item);
            if (!before.Remove(key, out T? prior))
            {
                lines.AppendLine((previous is null ? "Proposed  " : "New  ") + Quote(key));
            }
            else if (JsonElement.DeepEquals(JsonSerializer.SerializeToElement(prior, type), JsonSerializer.SerializeToElement(item, type)))
            {
                lines.AppendLine("Unchanged  " + Quote(key));
            }
            else
            {
                lines.AppendLine("Changed  " + Quote(key));
                lines.AppendLine("  Previously");
                describe(lines, prior);
                lines.AppendLine("  Proposed");
            }

            describe(lines, item);
        }

        foreach ((string key, T removed) in before)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lines.AppendLine("Removed  " + Quote(key));
            describe(lines, removed);
        }
    }

    private static void DescribeAddress(StringBuilder lines, SiteAddress address)
    {
        string admission = address.Access switch
        {
            SiteAddress.Everybody => "anyone",
            SiteAddress.SignedIn => "signed-in people",
            _ => "people with role " + Quote(address.Access),
        };
        lines.AppendLine(Culture($"    Open to {admission}. Request body limit {address.MostBytes} bytes."));
        lines.AppendLine($"    Input fields are {Names(address.Takes)}. Output fields are {Names(address.Gives)}.");
    }

    private static void DescribeFiles(StringBuilder lines, FileOperations file)
    {
        lines.AppendLine(Culture($"    {file.Kind} file limit in bytes is {file.MaximumBytes}."));
        if (file.Kind is not ("Text" or "Pdf"))
        {
            lines.AppendLine(Culture($"    The pixel limit is {file.MaximumPixels}."));
        }
        lines.AppendLine($"    Signed-in file routes use POST {Quote(file.UploadPath)}, GET {Quote(file.ReadPath)} and DELETE {Quote(file.RemovePath)}.");
        lines.AppendLine($"    Upload requires {Name(file.Upload)}. Download requires {Name(file.Read)}. Removal requires {Name(file.Remove)}.");
    }

    private static void DescribeChange(StringBuilder lines, SavedChange change)
    {
        lines.AppendLine($"    Prepare the request number with signed-in POST {Quote(change.PreparePath)}.");
        lines.AppendLine($"    {Quote(change.Address.Name)} with operation {change.Operation:D}.");
        DescribeAddress(lines, change.Address);
        lines.AppendLine(Culture($"    Keep the answer for {change.RetentionMs} milliseconds, up to {change.MaximumAnswerBytes} bytes."));
    }

    private static void DescribeCallRoute(StringBuilder lines, CallRoute route)
    {
        DescribeAddress(lines, route.Address);
        lines.AppendLine($"    The handler can select an outside call from {string.Join(", ", route.Calls.Select(Name))}.");
    }

    private static void DescribeCall(StringBuilder lines, CallPolicy call)
    {
        lines.AppendLine($"    {call.Method} {Quote(call.Address)}.");
        lines.AppendLine(Culture($"    Send up to {call.MaximumInputBytes} bytes for {Names(call.Takes)}."));
        lines.AppendLine(Culture($"    Accept up to {call.MaximumOutputBytes} bytes for {Names(call.Gives)}."));
        lines.AppendLine(call.Method == "GET" ? "    Reads may be retried." : call.HonorsRequestNumber
            ? "    The service honors the same request number on retries." : "    Send a change only once.");
    }

    internal static void DescribeRoute(StringBuilder lines, ActionRoute route)
    {
        DescribeAddress(lines, route.Address);
        foreach (RowAction action in route.Actions)
        {
            string who = action.Allow switch
            {
                PublicAccess => "anyone",
                ProgramAccess => "a verified program with a separate operator grant for this action",
                ProofForOne => "a caller with current proof for this action and record",
                Identified identified => "a verified person who " + string.Join(" OR ", identified.AnyOf.Select(ReasonText)),
                _ => throw new InvalidOperationException(),
            };
            Resource resource = action.Resource;
            string ownership = resource.Ownership is OwnedBy owner ? "owner field " + Name(owner.Field) : "shared records";
            lines.AppendLine($"    {Name(action.Name)} on {Name(resource.Table)} for {who}.");
            lines.AppendLine($"    Record key {Name(resource.Key)}, {ownership}.");
            foreach (Condition condition in action.RequireAll)
            {
                lines.AppendLine(condition is MemberOf member
                    ? $"    Also require membership for {Name(member.Field)} via {Link(member.Via)}."
                    : $"    Also require {Name(condition.Field)} to be true.");
            }

            lines.AppendLine("    " + EffectText(action.Effect));
        }
    }

    private static string Link(Relation link) => $"{Name(link.Table)} ({Name(link.Person)}, {Name(link.Target)})";

    private static string ReasonText(Reason reason) => reason switch
    {
        Role role => "has the role " + Quote(role.Name),
        Related related => "is linked to the record via " + Link(related.Via),
        Owner => "owns the record",
        _ => throw new InvalidOperationException(),
    };

    private static string EffectText(Effect effect) => effect switch
    {
        ReadOne one => $"Read by {DescribeField(one.KeyFrom)}. Return {Names(one.Gives)}.",
        ReadMany list => Culture($"Read up to {list.Most}. Return {Names(list.Gives)}."),
        CountRows count => $"Count all matching records. Return {DescribeField(count.Gives)} as one row.",
        Sum sum => $"Sum {DescribeField(sum.Source)} over all matching records. Return {DescribeField(sum.Gives)} as one row.",
        ChangeOne change => $"Change by {DescribeField(change.KeyFrom)}. Write {Names(change.Writes)}. Return {Names(change.Gives)}.",
        Create add => $"Create. Write {Names(add.Writes)}. Return {Names(add.Gives)}.",
        RemoveOne remove => $"Remove by {DescribeField(remove.KeyFrom)}.",
        _ => throw new InvalidOperationException(),
    };

    private static string Names(IReadOnlyList<Field> fields) =>
        fields.Count == 0 ? "none" : string.Join(", ", fields.Select(DescribeField));

    private static string DescribeField(Field field)
    {
        string label = Name(field.Name) + (field.Personal ? " (personal)" : "");
        string kind = field.Kind == Field.TextKind ? "text length" : Name(field.Kind);
        return Culture($"{label} [{kind} {field.Least} to {field.Most}]");
    }

    private static string Name(string text) => SiteCheck.IsFieldName(text) ? text : Quote(text);

    private static string Quote(string text) => JsonSerializer.Serialize(text, DeclarationJson.Default.String);

    private static string Culture(FormattableString text) => FormattableString.Invariant(text);
}
