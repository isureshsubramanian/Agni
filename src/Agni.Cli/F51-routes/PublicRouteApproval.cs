using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class PublicRouteApproval
{
    public const string Question = "Type yes to let everybody call these routes.";

    public const string WiderQuestion = "Type yes to let everybody call these routes and to approve everything else shown above.";

    public const string NameQuestion = "Enter the approver's name.";

    public static async Task<PublicRouteOutcome> AskAsync(
        CheckedFile file, IReadOnlyList<Baseline?> before, IReadOnlyList<string> others, string? by, TextReader? terminal, TextWriter display, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(display);
        IReadOnlyList<OpenItem> items = PublicRoutes.Of(file, PublicRouteCheck.ProgramName);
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

        if (added.FirstOrDefault(static item => !OpenApprovals.IsFunctionName(item.Function)) is { } hidden)
        {
            return Refused($"The file name in {DatabaseSheet.Shown(hidden.Function)} holds a character that a person cannot see, such as a line break or a mark that "
                + "turns the reading direction, so nothing was approved and nothing was written. Rename the file and run the command again.");
        }

        string shown = string.Join("\n", added.Select(static item => "  " + item.Plain));
        string approvalCommand = PublicRouteCheck.ApprovalCommand(file.Tree.File.Path);
        if (terminal is null)
        {
            return Refused(
                "Approving a public route needs a person at a terminal, and here input or error output is redirected, so nothing was approved "
                + $"and nothing was written. These routes would let everybody call them:\n{shown}\n"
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

        screen.Append("These routes let everybody call them, also people who are not signed in:\n").Append(shown).Append('\n');
        if (removed.Length > 0)
        {
            screen.Append("These approvals are removed, because no public route of this file matches them any more:\n");
            foreach (OpenApproval approval in removed)
            {
                screen.Append("  ").Append(approval.Subject).Append(", answered by ").Append(approval.Function).Append('\n');
            }
        }

        await display.WriteAsync(screen.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        string? answer = await PersonAtTerminal.AskAsync(others.Count > 0 ? WiderQuestion : Question, terminal, display, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(answer, "yes", StringComparison.Ordinal))
        {
            return Refused("The public routes were not approved, so nothing was written.");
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
