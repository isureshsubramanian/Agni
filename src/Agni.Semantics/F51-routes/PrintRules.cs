using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal static class PrintRules
{
    internal static void Check(IReadOnlyList<CheckedFile> files, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        CheckedFile[] running = [.. files.Where(static file => !ProofCode.IsProofFile(file.Tree.File.Path))];
        TableRoute[] routes = [.. running.SelectMany(static file => file.Routes.Select(route => new TableRoute(file, route)))];
        (CheckedFile File, SyntaxNode Call)[] prints = [.. running.SelectMany(static file => file.Tree.Root.DescendantNodesAndSelf()
            .Where(node => node.Kind == SyntaxKind.CallExpression && ReferenceEquals(file.SymbolOf(node), BuiltIns.Print))
            .Select(node => (file, node)))];
        if (routes.Length == 0 || prints.Length == 0)
        {
            return;
        }

        var reach = new TableReach(running);
        var reachedBy = new Dictionary<SyntaxNode, TableRoute>(ReferenceEqualityComparer.Instance);
        foreach (TableRoute route in routes)
        {
            foreach (SyntaxNode body in reach.From(route.Route.Declaration))
            {
                reachedBy.TryAdd(body, route);
            }
        }

        foreach ((CheckedFile file, SyntaxNode call) in prints)
        {
            if (reach.BodyOf(file, call) is not { } body || !reachedBy.TryGetValue(body, out TableRoute? route))
            {
                continue;
            }

            SyntaxNode callee = call.ChildNodes().FirstOrDefault() ?? call;
            found[file].Add(new Diagnostic(RouteRuleCodes.PrintReachedByRoute.Code, Severity.Error,
                $"The route {route.Shown} reaches this 'print', and a web server has no screen: what it writes is lost or mixed with other requests. "
                + "Write one line of the program's log with log(\"What happened\", name: value) instead, with fixed words first and each value named.",
                new SourceLocation(file.Tree.File, callee.Span),
                [new RelatedLocation(new SourceLocation(route.File.Tree.File, route.Route.Span), "the route is here")], null));
        }
    }
}
