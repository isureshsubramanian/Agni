using System.Diagnostics;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

using WebRoute = Agni.Runtime.WebRoute;

internal static class RouteMatcherTests
{
    private static readonly (string Method, string Address)[] s_routes =
    [
        ("GET", "/"),
        ("GET", "/items/{id}"),
        ("DELETE", "/items/{id}"),
        ("GET", "/items/new"),
        ("PUT", "/items/{id}/stock"),
        ("GET", "/items/{id}/photo"),
        ("POST", "/items/new/photo"),
        ("GET", "/items"),
        ("POST", "/contact"),
        ("GET", "/teams/{team}/people/{person}"),
    ];

    [Test]
    private static Task Each_request_is_found_refused_or_sent_away(CancellationToken cancellationToken)
    {
        WebRouteMatcher matcher = Matcher(s_routes);
        (string Method, string Path, WebMatchOutcome Outcome, int Route, string Values)[] rows =
        [
            ("GET", "/", WebMatchOutcome.Found, 0, string.Empty),
            ("GET", "/items/5", WebMatchOutcome.Found, 1, "5"),
            ("HEAD", "/items/5", WebMatchOutcome.Found, 1, "5"),
            ("DELETE", "/items/5", WebMatchOutcome.Found, 2, "5"),
            ("GET", "/items/new", WebMatchOutcome.Found, 3, string.Empty),
            ("DELETE", "/items/new", WebMatchOutcome.WrongMethod, -1, "GET,HEAD"),
            ("PUT", "/items/7/stock", WebMatchOutcome.Found, 4, "7"),
            ("GET", "/items/new/photo", WebMatchOutcome.WrongMethod, -1, "POST"),
            ("POST", "/items/new/photo", WebMatchOutcome.Found, 6, string.Empty),
            ("GET", "/items?word=tea&sort=Newest", WebMatchOutcome.Found, 7, string.Empty),
            ("GET", "/items/a%20b?x=/y/z", WebMatchOutcome.Found, 1, "a%20b"),
            ("GET", "/teams/blue/people/ann", WebMatchOutcome.Found, 9, "blue,ann"),
            ("GET", "/Items/5", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/5/", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/" + "/", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/" + "/stock", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/5/stock/x", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/a/b/c/d/e/f", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "items/5", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", string.Empty, WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/n%65w", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/%6E%65%77/photo", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/%69tems/5", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/..", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/%2e%2E", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/items/n%2565w", WebMatchOutcome.Found, 1, "n%2565w"),
            ("GET", "/items/%7Eann", WebMatchOutcome.Found, 1, "%7Eann"),
            ("GET", "/items/%", WebMatchOutcome.Found, 1, "%"),
            ("GET", "?a=1", WebMatchOutcome.NotFound, -1, string.Empty),
            ("GET", "/contact", WebMatchOutcome.WrongMethod, -1, "POST"),
            ("POST", "/items/5", WebMatchOutcome.WrongMethod, -1, "GET,HEAD,DELETE"),
            ("PUT", "/items/new", WebMatchOutcome.WrongMethod, -1, "GET,HEAD"),
            ("GET", "/items/7/stock", WebMatchOutcome.WrongMethod, -1, "PUT"),
            ("get", "/", WebMatchOutcome.WrongMethod, -1, "GET,HEAD"),
            ("PATCH", "/", WebMatchOutcome.WrongMethod, -1, "GET,HEAD"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WebMatch match = matcher.Match(row.Method, row.Path);
            string what = row.Method + " " + row.Path;
            Check.Equal(row.Outcome, match.Outcome, what);
            Check.Equal(row.Route, match.Number, "route of " + what);
            Check.Equal(row.Values, string.Join(',', row.Outcome == WebMatchOutcome.WrongMethod ? match.Allowed : match.Values), "values of " + what);
        }

        Check.Equal(WebMatchOutcome.NotFound, Matcher([]).Match("GET", "/").Outcome, "no routes");
        WebRouteMatcher open = Matcher([("GET", "/{x}/{y}"), ("GET", "/{x}")]);
        foreach (string path in new[] { "/account", "/health", "/account/login", "/health/deep", "/acc%6Funt/login", "/%68ealth" })
        {
            Check.Equal(WebMatchOutcome.NotFound, open.Match("GET", path).Outcome, path + " belongs to the framework");
        }

        Check.Equal("news,health", string.Join(',', open.Match("GET", "/news/health").Values), "a framework word further on");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Fixed_words_win_whatever_the_order_of_the_routes(CancellationToken cancellationToken)
    {
        (string Method, string Address)[] routes =
        [
            ("GET", "/{a}/{b}"),
            ("GET", "/x/{b}"),
            ("GET", "/{a}/y"),
            ("GET", "/x/y"),
            ("GET", "/x/{b}/z"),
            ("GET", "/{a}/y/w"),
        ];
        (string Path, string Address, string Values)[] rows =
        [
            ("/x/y", "/x/y", string.Empty),
            ("/x/q", "/x/{b}", "q"),
            ("/q/y", "/{a}/y", "q"),
            ("/q/r", "/{a}/{b}", "q,r"),
            ("/x/y/z", "/x/{b}/z", "y"),
            ("/x/y/w", "/{a}/y/w", "x"),
        ];
        int[] order = [.. Enumerable.Range(0, routes.Length)];
        for (int turn = 0; turn < 60; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            new Random(turn).Shuffle(order);
            WebRouteMatcher matcher = Matcher([.. order.Select(i => routes[i])]);
            foreach (var row in rows)
            {
                WebMatch match = matcher.Match("GET", row.Path);
                Check.Equal(row.Address, match.Route?.Address, row.Path + " in turn " + turn);
                Check.Equal(row.Values, string.Join(',', match.Values), "values of " + row.Path);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Matching_takes_time_in_line_with_the_request_and_refuses_twins(CancellationToken cancellationToken)
    {
        (string, string)[] twins = [("GET", "/items/{id}"), ("GET", "/items/{name}")];
        RouteCode.Refused<ArgumentException>(() => Matcher(twins), "two routes with one shape");
        _ = Matcher([("GET", "/items/{id}"), ("POST", "/items/{name}"), ("HEAD", "/items/{x}")]);
        const int Depth = 40;
        var hard = new List<(string, string)>();
        for (int i = 0; i < Depth; i++)
        {
            hard.Add(("GET", string.Concat(Enumerable.Repeat("/{v}", i)) + "/end"));
            hard.Add(("GET", string.Concat(Enumerable.Repeat("/x", i)) + "/{v}/stop"));
        }

        WebRouteMatcher matcher = Matcher(hard);
        string deep = string.Concat(Enumerable.Repeat("/x", Depth - 1)) + "/miss";
        string far = string.Concat(Enumerable.Repeat("/x", 200_000));
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 2000; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(WebMatchOutcome.NotFound, matcher.Match("GET", deep).Outcome, "deep miss");
            Check.Equal(WebMatchOutcome.NotFound, matcher.Match("GET", far).Outcome, "far too deep");
        }

        Check.Equal(WebMatchOutcome.Found, matcher.Match("GET", string.Concat(Enumerable.Repeat("/x", 5)) + "/end").Outcome, "five values then end");
        Check.Equal("/x/x/{v}/stop", matcher.Match("GET", "/x/x/x/stop").Route?.Address, "fixed words before the value");
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), "4000 hard requests took " + clock.Elapsed);
        return Task.CompletedTask;
    }

    private static WebRouteMatcher Matcher(IEnumerable<(string Method, string Address)> routes) =>
        new(routes.Select(static (route, number) => RouteCode.Route(number, route.Method, route.Address)));
}
