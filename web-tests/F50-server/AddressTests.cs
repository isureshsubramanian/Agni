using System.Net;
using Agni.TestRunner;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Agni.Web.Tests.Server;

internal static class AddressTests
{
    [Test]
    private static async Task Every_address_has_one_spelling(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        var rows = new List<(string Id, string Address, int Status, string? Has)>
        {
            ("A1", "/items/", 404, null),
            ("A1", "/Items", 404, null),
            ("A1", "/items", 200, null),
            ("A2", "/items/new", 200, "fixed word"),
            ("A2", "/items/7", 200, "id 7"),
            ("A7", "//items", 404, null),
            ("A7", "/items//7", 404, null),
            ("A7", "//evil.example/items", 404, null),
            ("A6", "http://evil.example/items", 400, null),
        };
        foreach (string address in new[] { "/a/%2e%2e/items", "/x/../items", "/items/.", "/items%2f7", "/items%2F7", "/items%5c7", "/items\\7", "/items/%00", "/items/%252f", "/items/7%", "/items/%zz", "/items/%ff", "/items/%c0%af", "/items/%ed%a0%80", "/items/%0a", "/items/7#x" })
        {
            rows.Add(("A6", address, 400, null));
        }

        foreach ((string id, string address, int status, string? has) in rows)
        {
            RawAnswer answer = await site.Get(address).ConfigureAwait(false);
            cases.Is(id, address, answer.Code == status && (has is null || answer.Text.Contains(has, StringComparison.Ordinal)), answer);
        }

        cases.Done();
    }

    [Test]
    private static async Task Methods_head_and_options_follow_the_routes(CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false);
        var cases = new CaseList();
        RawAnswer answer = await site.Post("/items", "{}").ConfigureAwait(false);
        cases.Is("A3", "405 and the list", answer.Code == 405 && answer.Text.Contains("Allow: GET, HEAD, OPTIONS", StringComparison.Ordinal), answer);
        answer = await site.Raw(RawClient.Request("HEAD", "/items/7"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("A4", "head", answer.Code == 200 && answer.Text.EndsWith("\r\n\r\n", StringComparison.Ordinal) && answer.Text.Contains("Content-Length: 4", StringComparison.Ordinal), answer);
        answer = await site.Raw(RawClient.Request("HEAD", "/me"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("A4", "head needs login", answer.Code == 401 && answer.Text.EndsWith("\r\n\r\n", StringComparison.Ordinal), answer);
        answer = await site.Raw(RawClient.Request("OPTIONS", "/items/7", "Origin: https://evil.example\r\nAccess-Control-Request-Method: DELETE\r\n"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("A5", "options", answer.Code == 204 && answer.Text.Contains("Allow: GET, HEAD, OPTIONS", StringComparison.Ordinal) && !answer.Text.Contains("Access-Control", StringComparison.Ordinal), answer);
        answer = await site.Raw(RawClient.Request("OPTIONS", "/items/7", "Origin: https://partner.example.com\r\n"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("A5", "options for a listed site", answer.Code == 204 && answer.Text.Contains("Access-Control-Allow-Methods: GET, HEAD, OPTIONS", StringComparison.Ordinal), answer);
        answer = await site.Raw(RawClient.Request("OPTIONS", "*"), cancellationToken: cancellationToken).ConfigureAwait(false);
        cases.Is("A5", "options star", answer.Code == 400, answer);
        cases.Done();
    }

    [Test]
    private static Task The_route_table_and_settings_are_checked_before_start(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cases = new CaseList();
        var anyone = new AccessRule(Public: true);
        RouteInput[] id = [ShopRoutes.Path("id", new(ValueKind.WholeNumber))];
        var calls = new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["b"], ["b"] = ["c"], ["c"] = [RouteCheck.ChangesData] };
        var work = new Dictionary<string, string> { ["GET /x"] = "a" };
        var approved = new HashSet<string>(["GET /ok", "GET /items/{id}", "GET /items/{name}", "POST /x", "GET /x"], StringComparer.Ordinal);
        bool Says(string problem, params WebRoute[] routes) => RouteCheck.Problems(routes, calls, work, approved).Any(found => found.Contains(problem, StringComparison.Ordinal));
        cases.Is("A8", "same address", Says("same address", new WebRoute(0, "GET", "/items/{id}", anyone, id), new WebRoute(1, "GET", "/items/{name}", anyone, [ShopRoutes.Path("name", new(ValueKind.Text))])));
        cases.Is("A8", "no parameter", Says("no parameter is called id", new WebRoute(0, "GET", "/items/{id}", anyone)));
        cases.Is("A8", "query without parameter", Says("no parameter is called n", new WebRoute(0, "GET", "/ok?n={n}", anyone)));
        cases.Is("A8", "not in the address", Says("not in the address", new WebRoute(0, "GET", "/ok", anyone, id)));
        cases.Is("A8", "body on get", Says("no body", new WebRoute(0, "GET", "/ok", anyone, Body: BodyKind.Json)));
        cases.Is("A8", "json without a shape", Says("exactly one body parameter", new WebRoute(0, "POST", "/x", anyone, Body: BodyKind.Json)));
        cases.Is("A8", "same number", Says("own number", new WebRoute(0, "GET", "/ok", anyone), new WebRoute(0, "POST", "/x", anyone)));
        cases.Is("A8", "unknown method", Says("method does not exist", new WebRoute(0, "PATCH", "/ok", anyone)));
        cases.Is("L3", "above the maximum", Says("fixed maximum", new WebRoute(0, "POST", "/x", anyone, Limits: new(200_000_000))));
        cases.Is("X1", "no rule", Says("who may use", new WebRoute(0, "GET", "/ok", null)));
        cases.Is("X3", "public", Says("must approve", new WebRoute(0, "GET", "/new", anyone)));
        cases.Is("H7", "three calls deep", Says("cannot change data", new WebRoute(0, "GET", "/x", anyone)));
        cases.Is("A8", "fine", RouteCheck.Problems([new WebRoute(0, "GET", "/ok", anyone)], calls, work, approved).Count == 0);
        var log = new MemoryLog();
        var settings = new List<(string What, WebServerSettings Settings, string Problem)>
        {
            ("no site", new WebServerSettings { SiteNames = [], Log = log }, "site name"),
            ("site with a port", new WebServerSettings { SiteNames = ["shop.example.com:80"], Log = log }, "plain host name"),
            ("plain other site", new WebServerSettings { SiteNames = ["a.example"], OtherSites = ["http://b.example"], Log = log }, "must be https"),
            ("http3", new WebServerSettings { SiteNames = ["a.example"], Log = log, Endpoints = [new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0), Protocols: HttpProtocols.Http1AndHttp2AndHttp3)] }, "HTTP/3 is off"),
            ("plain on the network", new WebServerSettings { SiteNames = ["a.example"], Log = log, Endpoints = [new WebEndpoint(new IPEndPoint(IPAddress.Any, 0))] }, "needs https"),
            ("per visitor", new WebServerSettings { SiteNames = ["a.example"], Log = log, PerVisitor = 0 }, "PerVisitor"),
        };
        foreach ((string what, WebServerSettings choice, string problem) in settings)
        {
            string message = string.Empty;
            try
            {
                _ = new WebServer([], static (_, _) => Task.CompletedTask, choice);
            }
            catch (ArgumentException refused)
            {
                message = refused.Message;
            }

            cases.Is("S1", what, message.Contains(problem, StringComparison.Ordinal), message);
        }

        cases.Done();
        return Task.CompletedTask;
    }
}
