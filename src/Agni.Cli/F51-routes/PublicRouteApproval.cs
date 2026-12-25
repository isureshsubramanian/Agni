using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class PublicRouteApproval
{
    private const string RoutesAsked = "everybody call these routes";

    private const string FilesAsked = "everybody read these files";

    private const string TablesAsked = "every caller of the routes reach every row of these tables";

    public const string NameQuestion = "Enter the approver's name.";

    public static async Task<PublicRouteOutcome> AskAsync(
        CheckedFile file, IReadOnlyList<Baseline?> before, IReadOnlyList<string> others, string? by, TextReader? terminal, TextWriter display, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(display);
        IReadOnlyList<OpenItem> items = OpenItems.Of(file, PublicRouteCheck.ProgramName);
        var old = new List<OpenApproval>();
        foreach (OpenApproval approval in before.SelectMany(static baseline => baseline?.OpenToEverybody ?? []))
        {
            if (!old.Any(approval.SameAs))
            {
                old.Add(approval);
            }
        }

        OpenApproval[] kept = [.. old.Where(approval => items.Any(approval.Covers))];
        OpenItem[] added = [.. items.Where(item => !old.Any(approval => approval.Covers(item)))];
        OpenApproval[] removed = [.. OpenApprovals.InOrder(old.Where(approval => !items.Any(approval.Covers)))];
        List<string> changes = [.. removed.Select(OpenApprovals.Removed)];
        if (added.Length == 0)
        {
            return new PublicRouteOutcome(kept, changes, null);
        }

        if (added.FirstOrDefault(static item => item.Kind.NeedsFunction && !OpenApprovals.IsFunctionName(item.Function)) is { } hidden)
        {
            return Refused($"The file name in {DatabaseSheet.Shown(hidden.Function)} holds a character that a person cannot see, such as a line break or a mark that "
                + "turns the reading direction, so nothing was approved and nothing was written. Rename the file and run the command again.");
        }

        OpenItem[] routes = [.. added.Where(static item => item.Kind == OpenKind.PublicRoute)];
        OpenItem[] files = [.. added.Where(static item => item.Kind == OpenKind.PublicFiles)];
        OpenItem[] tables = [.. added.Where(static item => item.Kind == OpenKind.SharedTable)];
        string shownRoutes = string.Join("\n", routes.Select(static item => "  " + item.Plain));
        string shownFiles = string.Join("\n", files.Select(static item => "  " + item.Plain));
        string shownTables = string.Join("\n", tables.Select(static item => "  " + item.Plain));
        string approvalCommand = PublicRouteCheck.ApprovalCommand(file.Tree.File.Path);
        if (terminal is null)
        {
            string what = routes.Length > 0 ? "Approving a public route" : files.Length > 0 ? "Approving public files" : "Approving a shared line";
            string listed = (routes.Length > 0 ? $"These routes would let everybody call them:\n{shownRoutes}\n" : string.Empty)
                + (files.Length > 0 ? $"These lines would let everybody read their files:\n{shownFiles}\n" : string.Empty)
                + (tables.Length > 0 ? $"These shared lines would let every caller of the routes reach every row of their tables:\n{shownTables}\n" : string.Empty);
            return Refused(
                $"{what} needs a person at a terminal, and here input or error output is redirected, so nothing was approved "
                + $"and nothing was written. {listed}"
                + $"A person reads them, runs {approvalCommand} at a terminal and types yes. An AI agent never does this.");
        }

        var screen = new System.Text.StringBuilder();
        bool first = before.All(static baseline => baseline is null);
        if (first)
        {
            screen.Append("This is the first approval of ").Append(DatabaseSheet.Shown(Path.GetFileName(file.Tree.File.Path)))
                .Append(". From then on a changed promise in this file needs a person's approval too.\n");
        }

        if (others.Count > 0)
        {
            screen.Append("This step also approves these other changes:\n");
            foreach (string other in others)
            {
                screen.Append("  ").Append(DatabaseSheet.Shown(other)).Append('\n');
            }
        }

        if (routes.Length > 0)
        {
            screen.Append("These routes let everybody call them, also people who are not signed in:\n").Append(shownRoutes).Append('\n');
        }

        if (files.Length > 0)
        {
            screen.Append("These lines let everybody read all files of their folders, also people who are not signed in:\n").Append(shownFiles).Append('\n');
        }

        if (tables.Length > 0)
        {
            screen.Append("These shared lines let every caller of the routes reach every row of their tables, also rows that belong to other people:\n")
                .Append(shownTables).Append('\n');
        }

        if (removed.Length > 0)
        {
            string none = removed.All(static approval => approval.Kind == OpenKind.PublicRoute) ? "no public route"
                : removed.All(static approval => approval.Kind == OpenKind.PublicFiles) ? "no public static line"
                : removed.All(static approval => approval.Kind == OpenKind.SharedTable) ? "no shared line"
                : removed.Any(static approval => approval.Kind == OpenKind.PublicFiles) ? "no public route, public static line or shared line" : "no public route or shared line";
            screen.Append("These approvals are removed, because ").Append(none).Append(" of this file matches them any more:\n");
            foreach (OpenApproval approval in removed)
            {
                screen.Append("  ").Append(OpenApprovals.Shown(approval)).Append('\n');
            }
        }

        await display.WriteAsync(screen.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        string[] asked = [.. new[] { (routes.Length, RoutesAsked), (files.Length, FilesAsked), (tables.Length, TablesAsked) }.Where(static part => part.Length > 0).Select(static part => part.Item2)];
        string question = "Type yes to let " + (asked.Length > 1 ? string.Join(", ", asked[..^1]) + " and " : string.Empty) + asked[^1]
            + (others.Count > 0 ? " and to approve everything else shown above." : ".");
        string? answer = await PersonAtTerminal.AskAsync(question, terminal, display, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(answer, "yes", StringComparison.Ordinal))
        {
            return Refused(routes.Length > 0 ? "The public routes were not approved, so nothing was written."
                : files.Length > 0 ? "The public files were not approved, so nothing was written." : "The shared lines were not approved, so nothing was written.");
        }

        string? name = by?.Trim() ?? await PersonAtTerminal.AskAsync(NameQuestion, terminal, display, cancellationToken).ConfigureAwait(false);
        if (name is null || !NamedApprovals.Valid(name))
        {
            return Refused("A named approver is required: nonempty, at most 100 characters and no control characters. Nothing was written.");
        }

        OpenApproval[] approved = [.. added.Select(item => new OpenApproval(item.Kind, item.Program, item.Subject, item.Function, name.Trim()))];
        changes.InsertRange(0, approved.Select(OpenApprovals.Added));
        return new PublicRouteOutcome([.. kept, .. approved], changes, null);
    }

    private static PublicRouteOutcome Refused(string message) => new([], [], message);
}
