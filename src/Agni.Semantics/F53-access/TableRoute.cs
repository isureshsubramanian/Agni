using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed record TableRoute(CheckedFile File, CheckedRoute Route)
{
    internal string Shape => CurrentAsker.RouteShape(Route.Method, Route.Pieces);

    internal bool IsMessage => ReferenceEquals(File.AccountMessage, Route);

    internal bool IsOpen => Route.Access.Any(static term => term.Kind is WebAccessKind.Public or WebAccessKind.Key);

    internal OwnerAccess Access => new(
        Route.Access.Any(static term => term.Kind == WebAccessKind.Public),
        Route.Access.Any(static term => term.Kind == WebAccessKind.SignedIn),
        [.. Route.Access.Where(static term => term.Kind == WebAccessKind.Role && term.Case is not null).Select(static term => term.Case!.Name)],
        [.. Route.Access.Where(static term => term.Kind == WebAccessKind.Key && term.Case is not null).Select(static term => term.Case!.Name)]);

    internal string AccessKey => string.Join(',', Route.Access.Select(static term => term.Kind + " " + term.Case?.Name).Order(StringComparer.Ordinal));

    internal string Shown
    {
        get
        {
            if (RouteLineSyntax.Of(Route.Declaration) is not { } line)
            {
                return IsMessage ? "'on account_message'" : Route.Method.ToLowerInvariant();
            }

            string text = File.Tree.File.Text;
            int end = line.Access?.Span.End ?? line.Address.Span.End;
            return text[line.Method.Span.Start..end];
        }
    }

    internal string OpenTo => Route.Access.FirstOrDefault(static term => term.Kind is WebAccessKind.Public or WebAccessKind.Key) is { } open
        ? open.Kind == WebAccessKind.Public ? "everyone ('public')" : $"the key {open.Case?.Name}"
        : "signed-in people";
}
