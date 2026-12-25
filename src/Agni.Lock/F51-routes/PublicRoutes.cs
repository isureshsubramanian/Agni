using Agni.Diagnostics;
using Agni.Semantics;
using WebAccessKind = Agni.Runtime.WebAccessKind;

namespace Agni.Lock;

public static class PublicRoutes
{
    public static IReadOnlyList<OpenItem> Of(CheckedFile file, string program)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(program);
        SourceFile source = file.Tree.File;
        string module = file.ModuleName ?? Path.GetFileNameWithoutExtension(source.Path);
        return [.. file.Routes
            .Where(static route => route.Access.Any(static term => term.Kind == WebAccessKind.Public))
            .OrderBy(static route => route.Span.Start)
            .Select(route => new OpenItem(
                OpenKind.PublicRoute,
                program,
                route.Shape,
                module + "." + route.Function.Name,
                source.Text.Substring(route.Span.Start, route.Span.Length),
                new SourceLocation(source, route.Span))),
            .. PublicStaticLines.Of(file, program, module)];
    }

    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(
        IReadOnlyList<CheckedFile> files, string program, Func<string, string> approvalCommand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(approvalCommand);
        var diagnostics = new List<Diagnostic>();
        foreach (CheckedFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<OpenItem> items = OpenItems.Of(file, program);
            if (items.Count == 0)
            {
                continue;
            }

            SourceFile source = file.Tree.File;
            IReadOnlyList<string> paths = Baseline.PathsFor(source.Path);
            var approved = new List<OpenApproval>();
            bool readable = true;
            foreach (string path in paths)
            {
                (Baseline? baseline, _, Diagnostic? error) = await ApprovalLock.ReadAsync(
                    source, path, ApprovalLock.BaselineName(path, paths.Count > 1), cancellationToken).ConfigureAwait(false);
                if (error is not null)
                {
                    diagnostics.Add(error);
                    readable = false;
                }
                else if (baseline is not null)
                {
                    approved.AddRange(baseline.OpenToEverybody);
                }
            }

            if (!readable)
            {
                continue;
            }

            diagnostics.AddRange(items
                .Where(item => !approved.Any(approval => approval.Covers(item)))
                .Select(item => item.Kind == OpenKind.SharedTable
                    ? new Diagnostic(RouteRuleCodes.SharedLineNotApproved.Code, Severity.Error,
                        $"Every caller of the routes reaches every row of the table {item.Subject}, also rows that belong to other people, and no person has "
                        + $"approved that: {item.Written}. Ask a person to read it and to run {approvalCommand(source.Path)} at a terminal; "
                        + "an AI agent never approves it.",
                        item.Location)
                    : new Diagnostic(PublicRouteCodes.PublicRouteNotApproved.Code, Severity.Error,
                        (item.Kind == OpenKind.PublicFiles
                            ? $"Everybody can read these files, also people who are not signed in, and no person has approved that: {item.Written}, "
                                + $"the folder {item.Function}. "
                            : $"Everybody can call this route, also people who are not signed in, and no person has approved that: {item.Written}, "
                                + $"answered by {item.Function}. ")
                        + $"Ask a person to read it and to run {approvalCommand(source.Path)} at a terminal; "
                        + "an AI agent never approves it.",
                        item.Location)));
        }

        return diagnostics;
    }
}
