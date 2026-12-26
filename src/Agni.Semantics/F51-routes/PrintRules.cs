using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal static class PrintRules
{
    internal static void Check(IReadOnlyList<CheckedFile> files, IReadOnlyList<CheckedFile> packages, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        CheckedFile[] running = [.. files.Where(static file => !ProofCode.IsProofFile(file.Tree.File.Path))];
        TableRoute[] routes = [.. running.SelectMany(static file => file.Routes.Concat(file.AccountMessage is { } message ? [message] : []).Select(route => new TableRoute(file, route)))];
        PackagePrints inPackages = new(packages);
        (CheckedFile File, SyntaxNode Call, string? Package)[] prints = [.. running.SelectMany(file => file.Tree.Root.DescendantNodesAndSelf()
            .Where(static node => node.Kind == SyntaxKind.CallExpression)
            .Select(node => (File: file, Call: node, Package: inPackages.Of(file.SymbolOf(node))))
            .Where(use => use.Package is not null || ReferenceEquals(file.SymbolOf(use.Call), BuiltIns.Print)))];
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

        foreach ((CheckedFile file, SyntaxNode call, string? package) in prints)
        {
            if (reach.BodyOf(file, call) is not { } body || !reachedBy.TryGetValue(body, out TableRoute? route))
            {
                continue;
            }

            string who = route.IsMessage ? "The message function" : "The route";
            SyntaxNode callee = call.ChildNodes().FirstOrDefault() ?? call;
            found[file].Add(new Diagnostic(RouteRuleCodes.PrintReachedByRoute.Code, Severity.Error,
                package is null
                    ? $"{who} {route.Shown} reaches this 'print', and a web server has no screen: what it writes is lost or mixed with other requests. "
                        + "Write one line of the program's log with log(\"What happened\", name: value) instead, with fixed words first and each value named."
                    : $"{who} {route.Shown} calls {package}, which reaches a 'print', and a web server has no screen: what it writes is lost or mixed with other requests. "
                        + "Call another function of the package here, or use a version of the package that does not print.",
                new SourceLocation(file.Tree.File, callee.Span),
                [new RelatedLocation(new SourceLocation(route.File.Tree.File, route.Route.Span), route.IsMessage ? "the message function is here" : "the route is here")], null));
        }
    }
}
